using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using UnityEngine;

namespace DecoRenderer
{
    /// <summary>
    /// 1b: 맵을 열 때 할 계획(입장 심사 → 정적 표 → 정렬 계획)을 만들고 결과를 기록한다. 아직 그리지 않는다.
    /// </summary>
    /// <summary>맵 하나의 계획. 맵을 열 때 만들고 판이 바뀌어도(재시작) 그대로 쓴다.</summary>
    internal sealed class Plan : IDisposable
    {
        public scrDecorationManager Manager;
        public string Level;
        public List<scrVisualDecoration> Owned;
        public SortPlan Sort;
        public int FinalOwned;
        /// <summary>장식 수와 상관없이 이 맵을 원래 경로로 두는 이유(다른 모드의 장식 패치 등). null이면 없음.</summary>
        public string Blocked;

        /// <summary>맵 단위 판정(1g): GPU 경로를 쓰지 않는 이유, 쓰면 null. 장식 수 기준은 부를 때의 설정값으로 본다.</summary>
        public string Refuse(int minOwned)
        {
            if (Blocked != null) return Blocked;
            if (FinalOwned == 0) return "맡을 장식 없음";
            if (FinalOwned < minOwned) return $"맡을 장식 {FinalOwned}개 < 기준 {minOwned}개";
            return null;
        }
        public Atlas Atlas;
        public HashSet<string> ImageTargets = new HashSet<string>();
        public List<scrDecoration> AllRef;
        public int AllCount;
        /// <summary>지금 맵의 계획인지. 맵을 바꿔도 장식 매니저 객체는 남을 수 있어 장식 목록·맵 이름·장식 생존까지 본다.</summary>
        public bool Valid
        {
            get
            {
                var m = scrDecorationManager.instance;
                if (Manager == null || m != Manager || m.allDecorations != AllRef || AllRef == null || AllRef.Count != AllCount) return false;
                if (Expired || Level != Session.LevelName()) return false;
                // 맡은 장식이 지워졌는지: 부를 때마다 1024개씩 돌아가며 본다(전부 보면 수만 개라 매번은 비싸다).
                int cnt = Owned.Count;
                for (int j = 0; j < cnt && j < 1024; j++)
                {
                    if (validCursor >= cnt) validCursor = 0;
                    if (Owned[validCursor++] == null) return false;
                }
                return true;
            }
        }
        int validCursor;

        /// <summary>판 시작 때 상태가 계획과 달라 이 계획을 버렸다. 다음 판 준비 때 다시 만든다.</summary>
        public bool Expired;

        /// <summary>
        /// 계획을 만든 뒤 맡은 장식의 정렬 순서·정렬층·레이어·깊이·마스크 대상, 또는 카메라 구성이 바뀌었는지. 바뀌었으면 요약, 아니면 null.
        /// 계획은 판 준비 때 만들고 다음 판에도 다시 쓰므로, 그 사이에 게임이 바꾼 것이 있으면 구간·스텐실이 어긋나 장식이 가려질 수 있다.
        /// </summary>
        public string Stale()
        {
            var cams = Camera.allCameras;
            var masks = new int[cams.Length];
            for (int c = 0; c < cams.Length; c++) masks[c] = cams[c].cullingMask;
            Array.Sort(masks);
            if (masks.Length != Sort.CamMasks.Length) return $"카메라 {Sort.CamMasks.Length}대 → {masks.Length}대";
            for (int c = 0; c < masks.Length; c++) if (masks[c] != Sort.CamMasks[c]) return "카메라가 그리는 레이어가 바뀜";
            int order = 0, layer = 0, z = 0, mask = 0, gone = 0;
            string first = null;
            foreach (var e in Sort.Entries)
            {
                if (e.owned < 0 || Sort.Demoted.Contains(e.owned)) continue;
                var r = e.r as SpriteRenderer;
                if (r == null || Owned[e.owned] == null) { gone++; continue; }
                bool bad = false;
                if (r.sortingOrder != e.order || SortingLayer.GetLayerValueFromID(r.sortingLayerID) != e.sortLayer) { order++; bad = true; }
                if (r.gameObject.layer != e.unityLayer) { layer++; bad = true; }
                float nz = r.transform.position.z;
                if (Mathf.Abs(nz - e.z) > 1e-3f) { z++; bad = true; }
                if (MaskOf(r) != e.mask) { mask++; bad = true; }
                if (bad && first == null)
                    first = $"'{r.name}' 순서 {e.order}→{r.sortingOrder}, 레이어 {e.unityLayer}→{r.gameObject.layer}, 깊이 {e.z:G6}→{nz:G6}, 마스크 {e.mask}→{MaskOf(r)}";
            }
            if (order + layer + z + mask + gone == 0) return null;
            return $"순서 {order}, 레이어 {layer}, 깊이 {z}, 마스크 {mask}, 사라짐 {gone} (예: {first ?? "-"})";
        }

        public static byte MaskOf(SpriteRenderer r)
        {
            var mi = r.maskInteraction;
            return (byte)(mi == SpriteMaskInteraction.VisibleInsideMask ? 1 : mi == SpriteMaskInteraction.VisibleOutsideMask ? 2 : 0);
        }

        /// <summary>맡은 장식이 지금 쓰는 텍스처와 곡 중 바뀌어 들어올 이미지로 쪽 배열을 만든다.</summary>
        public void EnsureAtlas()
        {
            if (Atlas != null) return;
            var texs = new List<Texture2D>();
            foreach (int i in Sort.DrawOrder) { var sp = Owned[i].spriteRenderer.sprite; if (sp != null) texs.Add(sp.texture); }
            var holder = Manager != null ? Manager.imageHolder : null;
            if (holder != null && holder.customSprites != null)
                foreach (var name in ImageTargets)
                    if (holder.customSprites.TryGetValue(name, out var cs) && cs != null && cs.texture != null) texs.Add(cs.texture);
            // 감싸서 읽는 텍스처(반복 타일이 쓰는 이미지)는 쪽 배열로 흉내 낼 수 없어 원본으로 그린다. 게임이 감싸기를 나중에 켜므로 반복 장식도 같이 본다.
            var wrapped = new HashSet<Texture2D>();
            if (Manager != null)
                foreach (var d in Manager.allDecorations)
                    if (d is scrVisualDecoration v && (v.repeatX != 1f || v.repeatY != 1f) && v.spriteRenderer != null && v.spriteRenderer.sprite != null)
                        wrapped.Add(v.spriteRenderer.sprite.texture);
            texs.RemoveAll(t => t == null || wrapped.Contains(t) || t.wrapModeU != TextureWrapMode.Clamp || t.wrapModeV != TextureWrapMode.Clamp);
            Atlas = Atlas.Build(texs, (long)Mod.Settings.AtlasMaxMB * 1048576);
            Log.Info($"쪽 배열: {Atlas.Pages}쪽 {Atlas.Bytes / 1048576}MB, 넣음 {Atlas.Packed}, 원본 그대로 {Atlas.Skipped}");
        }

        public void Dispose()
        {
            Atlas?.Dispose();
            Atlas = null;
        }

        public void DisposeAtlas() => Dispose();
    }

    internal static class RenderPlan
    {
        public static readonly List<string> LastSummary = new List<string>();
        public static Plan Current;

        public static void Patch(HarmonyLib.Harmony h)
        {
            h.Patch(HarmonyLib.AccessTools.Method(typeof(scrDecorationManager), nameof(scrDecorationManager.FinishUpdateDecorations)),
                postfix: new HarmonyLib.HarmonyMethod(typeof(RenderPlan), nameof(LoadedPostfix)));
            var play = HarmonyLib.AccessTools.Method(typeof(scnEditor), nameof(scnEditor.Play));
            if (play != null) h.Patch(play, postfix: new HarmonyLib.HarmonyMethod(typeof(RenderPlan), nameof(EditorPlayPostfix)));
        }

        // 편집기에서 플레이를 누른 직후. 게임이 이 프레임에서 레벨을 다시 준비하느라 원래 오래 멈추므로, 계획도 여기서 만든다.
        // 그러지 않으면 곡 첫 프레임(Session.Begin)에서 만들게 되어 곡 시작이 끊긴다(Arche 745ms). 판 시작 때 계획이 맞지 않으면 그때 다시 만든다.
        static void EditorPlayPostfix()
        {
            try
            {
                if (!Mod.Settings.PlanLog && !Mod.Settings.Mirror) return;
                var m = scrDecorationManager.instance;
                if (m == null || m.allDecorations == null || m.allDecorations.Count == 0) return;
                if (Current != null && Current.Valid) return;
                Log.Info("편집기 플레이: 계획을 만든다");
                Run(Session.LevelName());
            }
            catch (Exception e) { Log.Error("편집기 플레이 뒤 계획", e); }
        }

        // 맵을 다 불러온 직후(장식·이벤트가 다 만들어진 뒤). 편집기에서는 하지 않는다.
        static void LoadedPostfix()
        {
            try
            {
                if (ADOBase.isLevelEditor || scnGame.instance == null) return;
                if (!Mod.Settings.PlanLog && !Mod.Settings.Mirror) return;
                Log.Info("맵 불러옴: 계획을 만든다");
                Run(Session.LevelName());
            }
            catch (Exception e) { Log.Error("맵 불러온 뒤 계획", e); }
        }

        public static void Clear()
        {
            MirrorRenderer.Stop(null, false);   // 맵이 바뀜
            Current?.Dispose();
            Current = null;
        }

        public static void Run(string level)
        {
            Clear();
            var lines = new List<string>();
            try { Build(level, lines); }
            catch (Exception e)
            {
                Log.Error("계획 만들기", e);
                lines.Add("실패: " + e.Message);
            }
            LastSummary.Clear();
            LastSummary.AddRange(lines.Take(8));
            foreach (var l in lines) Log.Info("[계획] " + l);
            try
            {
                var dir = Path.Combine(Mod.Dir, "plan-log");
                Directory.CreateDirectory(dir);
                var safe = new string(level.Select(ch => Path.GetInvalidFileNameChars().Contains(ch) || ch == '/' ? '_' : ch).ToArray());
                File.WriteAllLines(Path.Combine(dir, DateTime.Now.ToString("yyyyMMdd-HHmmss") + "_" + safe + ".txt"), lines);
            }
            catch (Exception e) { Log.Error("계획 기록 쓰기", e); }
        }

        static void Build(string level, List<string> o)
        {
            var mgr = scrDecorationManager.instance;
            if (mgr == null || mgr.allDecorations == null) { o.Add("장식 매니저 없음"); return; }
            var sw = Stopwatch.StartNew();
            ShaderBundle.Load();

            // ---- 입장 심사 ----
            var adm = new Admission(mgr);
            long tAdm0 = sw.ElapsedMilliseconds;
            var owned = new List<scrVisualDecoration>();
            var ownedSet = new HashSet<scrDecoration>();
            var reasons = new Dictionary<string, int>();
            int visual = 0;
            foreach (var d in mgr.allDecorations)
            {
                if (d == null) continue;
                if (d is scrVisualDecoration) visual++;
                var why = adm.Reason(d);
                if (why == null) { owned.Add((scrVisualDecoration)d); ownedSet.Add(d); }
                else { reasons.TryGetValue(why, out int c); reasons[why] = c + 1; }
            }
            long tAdm = sw.ElapsedMilliseconds;

            // ---- 정렬 계획 ----
            var ownedRenderers = new List<Renderer>(owned.Count);
            var skip = new HashSet<Renderer>();
            foreach (var v in owned)
            {
                ownedRenderers.Add(v.spriteRenderer);
                if (v.spriteMask != null) skip.Add(v.spriteMask);
                if (v.meshRendererObj != null)
                    foreach (var r in v.meshRendererObj.GetComponentsInChildren<Renderer>(true)) skip.Add(r);
            }
            // 판 중에 색을 그리지 않는 렌더러는 정렬 순서에 끼지 않는다(동점·구간 끊김의 대부분이 이것이었다).
            //  - 선택 테두리·히트박스 테두리: 에디터 표시용, 판 중에는 꺼져 있다.
            //  - 옛 방식(disableV15Features)의 장식 메시 렌더러: UpdateShader(disable)가 늘 끈다.
            //  - SpriteMask: 스텐실만 쓴다. 맡은 장식 중 마스크 대상의 스텐실 시점은 SortPlan이 따로 맞춘다.
            bool oldMode = ADOBase.controller != null && ADOBase.controller.disableV15Features;
            int neverDraw = 0;
            var maskBounds = new List<long>();   // 사용자 범위 마스크의 뒤·앞 정렬 위치: 이 위치에서 스텐실이 바뀐다
            foreach (var d in mgr.allDecorations)
            {
                if (d == null) continue;
                foreach (var go in new[] { d.selectionBordersObject, d.hitboxBordersObject })
                    if (go != null) foreach (var r in go.GetComponentsInChildren<Renderer>(true)) if (skip.Add(r)) neverDraw++;
                if (d is scrVisualDecoration vd)
                {
                    if (vd.spriteMask != null && skip.Add(vd.spriteMask)) neverDraw++;
                    // 옛 방식의 마스크 장식은 spriteRenderer를 켜지 않는다(SetVisible·SetMaskingType 모두 !isMask). 곡 중 마스크 설정이 바뀌는 것은 남긴다.
                    if (oldMode && vd.isMask() && !adm.MaskMayChange(vd) && vd.spriteRenderer != null && skip.Add(vd.spriteRenderer)) neverDraw++;
                    if (oldMode && vd.isMask() && vd.spriteMask != null && vd.spriteMask.isCustomRangeActive)
                    {
                        var m = vd.spriteMask;
                        maskBounds.Add(SortPlan.Key(SortingLayer.GetLayerValueFromID(m.backSortingLayerID), m.backSortingOrder));
                        maskBounds.Add(SortPlan.Key(SortingLayer.GetLayerValueFromID(m.frontSortingLayerID), m.frontSortingOrder));
                    }
                    if (oldMode && vd.meshRendererObj != null)
                        foreach (var r in vd.meshRendererObj.GetComponentsInChildren<Renderer>(true)) if (skip.Add(r)) neverDraw++;
                }
            }
            Camera cam = null;
            var ctrl = scrController.instance;
            if (ctrl != null && ctrl.camy != null) cam = ctrl.camy.camobj;
            if (cam == null) cam = Camera.main;
            var sort = new SortPlan();
            var maskModes = new byte[owned.Count];
            for (int i = 0; i < owned.Count; i++)
            {
                var mi = owned[i].spriteRenderer.maskInteraction;
                maskModes[i] = (byte)(mi == SpriteMaskInteraction.VisibleInsideMask ? 1 : mi == SpriteMaskInteraction.VisibleOutsideMask ? 2 : 0);
            }
            sort.Build(ownedRenderers, skip, cam, maskModes, maskBounds);
            long tSort = sw.ElapsedMilliseconds;

            int finalOwned = owned.Count - sort.Demoted.Count;
            var plan = new Plan { Manager = mgr, Level = level, Owned = owned, Sort = sort, FinalOwned = finalOwned, AllRef = mgr.allDecorations, AllCount = mgr.allDecorations.Count };
            Current = plan;
            var finalSet = new HashSet<scrDecoration>();
            for (int i = 0; i < owned.Count; i++) if (!sort.Demoted.Contains(i)) finalSet.Add(owned[i]);

            // ---- 정적 표 요약 (1c 아틀라스 준비) ----
            var texIds = new HashSet<int>();
            var spriteIds = new HashSet<int>();
            long area = 0; int maxSide = 0, oversized = 0, noSprite = 0, pointSampled = 0, hiddenNow = 0;
            foreach (var v in owned)
            {
                var sp = v.spriteRenderer.sprite;
                if (!v.smoothing) pointSampled++;
                if (!v.spriteRenderer.enabled) hiddenNow++;
                if (sp == null) { noSprite++; continue; }
                if (sp.texture != null) texIds.Add(sp.texture.GetInstanceID());
                if (!spriteIds.Add(sp.GetInstanceID())) continue;
                var rc = sp.textureRect;
                int w = Mathf.CeilToInt(rc.width), h = Mathf.CeilToInt(rc.height);
                maxSide = Math.Max(maxSide, Math.Max(w, h));
                if (w > 4092 || h > 4092) { oversized++; continue; }
                area += (long)(w + 4) * (h + 4);
            }
            int pages = (int)Math.Ceiling(area / (4096.0 * 4096.0 * 0.85));
            int customSprites = mgr.imageHolder != null && mgr.imageHolder.customSprites != null ? mgr.imageHolder.customSprites.Count : -1;

            // ---- 이동 이벤트 ----
            int evAll = 0, evMixed = 0, evNone = 0, evEmpty = 0;
            var instant = new Dictionary<string, int>();
            void Inst(string k) { instant.TryGetValue(k, out int c); instant[k] = c + 1; }
            foreach (var mv in adm.MoveEvents)
            {
                var t = adm.Targets(mv);
                if (t.Count == 0) { evEmpty++; continue; }
                int mine = 0;
                foreach (var d in t) if (finalSet.Contains(d)) mine++;
                if (mine == 0) { evNone++; continue; }
                if (mine == t.Count) evAll++; else evMixed++;
                if (mv.visibleUsed) Inst("visible");
                if (mv.depthUsed) Inst("depth");
                if (mv.imageFilenameUsed) Inst("이미지");
                if (mv.originalSizeUsed) Inst("원본크기");
                if (mv.cropPivotOffsetUsed) Inst("크롭");
                if (mv.smoothingUsed) Inst("smoothing");
                if (mv.movementTypeUsed) Inst("배치종류");
                if (mv.parallaxUsed) Inst("시차배율");
            }
            // ---- 텍스처 방식 판단용: 그리는 순서에서 텍스처가 바뀌는 횟수, 크기 분포, 원본 형식 ----
            int texRuns = 0, hybridRuns = 0;
            foreach (var seg in sort.Segments)
            {
                int prev = int.MinValue, prevH = int.MinValue;
                for (int k = seg.start; k < seg.start + seg.count; k++)
                {
                    var sp = owned[sort.DrawOrder[k]].spriteRenderer.sprite;
                    var tex = sp != null ? sp.texture : null;
                    int id = tex != null ? tex.GetInstanceID() : 0;
                    int idH = tex != null && Math.Max(tex.width, tex.height) <= 2048 ? 1 : id;   // 2048 이하는 쪽 배열 하나에 들어간다고 가정
                    if (id != prev) { texRuns++; prev = id; }
                    if (idH != prevH) { hybridRuns++; prevH = idH; }
                }
            }
            var buckets = new[] { 256, 1024, 2048, 4096, int.MaxValue };
            var bCount = new int[buckets.Length]; var bPix = new double[buckets.Length];
            var formats = new Dictionary<string, int>();
            int withMips = 0; long origBytes = 0;
            var texSeen = new HashSet<int>();
            foreach (var v in owned)
            {
                var sp = v.spriteRenderer.sprite;
                var tex = sp != null ? sp.texture : null;
                if (tex == null || !texSeen.Add(tex.GetInstanceID())) continue;
                int side = Math.Max(tex.width, tex.height);
                int bi = 0; while (side > buckets[bi]) bi++;
                bCount[bi]++; bPix[bi] += (double)tex.width * tex.height / 1e6;
                string f = tex.format + (tex.mipmapCount > 1 ? "+mip" : "") + "/" + tex.filterMode;
                formats.TryGetValue(f, out int c); formats[f] = c + 1;
                if (tex.mipmapCount > 1) withMips++;
                origBytes += UnityEngine.Profiling.Profiler.GetRuntimeMemorySizeLong(tex);
            }
            var imgTargets = new HashSet<string>();
            foreach (var mv in adm.MoveEvents)
                if (mv.imageFilenameUsed && mv.targetImageFilename != null)
                    foreach (var d in adm.Targets(mv)) if (finalSet.Contains(d)) { imgTargets.Add(mv.targetImageFilename); break; }

            long tTotal = sw.ElapsedMilliseconds;

            plan.ImageTargets = imgTargets;
            // ---- 맵 단위 판정 (1g): 원래 경로로 둘 맵이면 쪽 배열(수백 MB)도 만들지 않는다 ----
            plan.Blocked = adm.ForeignPatches.Count > 0 ? "다른 모드가 장식 메서드를 패치함" : null;
            string refuse = plan.Refuse(Mod.Settings.MirrorMinOwned);
            string atlasLine = !Mod.Settings.Mirror ? "쪽 배열: 안 만듦 (미러 그리기 꺼짐)" : Mod.Settings.MultiTex ? "쪽 배열: 안 만듦 (원본 텍스처 여러 장 방식)" : "쪽 배열: 안 만듦 (원래 경로 판정)";
            // 여러 장 방식이면 만들지 않는다. 만들었다가 지워도 그 사이 게임 텍스처가 VRAM 밖으로 밀려나 그 세션 내내 느려진다(CICADA에서 측정).
            if (Mod.Settings.Mirror && !Mod.Settings.MultiTex && refuse == null)
            {
                long t0 = sw.ElapsedMilliseconds;
                plan.EnsureAtlas();
                var at = plan.Atlas;
                atlasLine = $"쪽 배열: {at.Arrays.Count}개 배열 {at.Pages}쪽 ({at.PageSize}px, {at.Bytes / 1048576}MB), 넣음 {at.Packed}, 원본 그대로 {at.Skipped} {at.Note} ({sw.ElapsedMilliseconds - t0}ms)";
            }

            // ---- 정리 ----
            string verdict = refuse != null ? "원래 경로 (" + refuse + ")" : "GPU 경로";
            int s1 = 0, s10 = 0, s100 = 0, sBig = 0, maxSeg = 0;
            foreach (var s in sort.Segments)
            {
                if (s.count == 1) s1++; else if (s.count < 10) s10++; else if (s.count < 100) s100++; else sBig++;
                maxSeg = Math.Max(maxSeg, s.count);
            }
            o.Add($"맵 {level}: 판정 {verdict}");
            o.Add($"장식 {mgr.allDecorations.Count}개 (이미지 {visual}), 심사 통과 {owned.Count}, 동점으로 내림 {sort.Demoted.Count} (그중 마스크 경계 {sort.MaskDemoted}), 최종 맡음 {finalOwned}");
            o.Add($"구간 렌더러 {sort.Segments.Count}개 (크기 1: {s1}, 2~9: {s10}, 10~99: {s100}, 100+: {sBig}, 최대 {maxSeg})");
            o.Add($"동점 구간: 동점 없는 키로 해결 {sort.RunsTiedFree}, 셰이더 순서 가정에 기댐 {sort.RunsShaderDependent} ({sort.ShaderNote}, 우리 셰이더 ID {sort.SegShaderId})");
            o.Add($"아틀라스 예상: 이미지 {spriteIds.Count}개 / 텍스처 {texIds.Count}개, 4096 쪽 {pages}장 (~{pages * 64}MB), 가장 큰 변 {maxSide}, 4092 초과 {oversized}, 스프라이트 없음 {noSprite}, 맵 이미지 목록 {customSprites}");
            o.Add($"이동 이벤트 {adm.MoveEvents.Count}개: 대상 전부 맡음 {evAll}, 섞임 {evMixed}, 안 맡음 {evNone}, 대상 없음 {evEmpty}");
            o.Add("맡은 장식에 닿는 즉시 속성: " + Join(instant));
            o.Add($"텍스처 바뀜(그리기 수): 원본 텍스처 그대로 {texRuns}, 2048 이하만 쪽 배열 {hybridRuns}, 구간 {sort.Segments.Count}");
            {
                var names = new[] { "~256", "~1024", "~2048", "~4096", "4096+" };
                var parts = new List<string>();
                for (int i = 0; i < buckets.Length; i++) parts.Add($"{names[i]} {bCount[i]}개/{bPix[i]:0.#}MP");
                o.Add($"텍스처 크기: {string.Join(", ", parts)}; 밉맵 있음 {withMips}, 원본 메모리 {origBytes / 1048576}MB");
            }
            o.Add("텍스처 형식: " + Join(formats));
            o.Add($"곡 중 바뀌어 들어올 이미지 {imgTargets.Count}개 (지금 쓰는 {spriteIds.Count}개 외 포함)");
            o.Add($"맡은 장식 중 점 샘플링 {pointSampled}, 지금 꺼져 있음 {hiddenNow}");
            o.Add("제외 이유: " + Join(reasons));
            if (adm.ForeignPatches.Count > 0) o.Add("다른 모드 패치: " + string.Join(", ", adm.ForeignPatches));
            o.Add($"카메라 {sort.Cameras}대, 정렬 대상 렌더러 {sort.Renderers}개 (판 중 그리지 않아 뺀 {neverDraw}), 내림 반복 {sort.DemoteIterations}회");
            o.Add(atlasLine);
            o.Add($"걸린 시간: 심사 {tAdm}ms (이벤트·필터 수집 {tAdm0}ms 포함), 정렬 {tSort - tAdm}ms, 전체 {tTotal}ms");

            // 정렬층별 맡은 수(상위)와 내린 장식의 동점 상대 예시
            var byLayer = new Dictionary<string, int>();
            foreach (var s in sort.Segments)
            {
                string k = SortingLayer.IDToName(s.sortLayerId);
                byLayer.TryGetValue(k, out int c); byLayer[k] = c + s.count;
            }
            o.Add("정렬층별 맡은 수: " + Join(byLayer));
            // 내림이 일어난 동점 묶음마다, 묶음 안의 맡지 않은(내린 것 제외) 렌더러 종류를 센다
            var tieKinds = new Dictionary<string, int>();
            for (int i = 0; i < sort.Entries.Count; )
            {
                int j = i;
                bool anyDemoted = false;
                var a0 = sort.Entries[i];
                while (j < sort.Entries.Count)
                {
                    var b = sort.Entries[j];
                    if (b.camMask != a0.camMask || b.sortLayer != a0.sortLayer || b.order != a0.order || b.queue != a0.queue || b.dist != a0.dist) break;
                    if (b.demoted) anyDemoted = true;
                    j++;
                }
                if (anyDemoted)
                    for (int k = i; k < j; k++)
                    {
                        var b = sort.Entries[k];
                        if (b.owned >= 0) continue;
                        string kind = b.r.GetType().Name + "(" + (b.r.sharedMaterial != null && b.r.sharedMaterial.shader != null ? b.r.sharedMaterial.shader.name : "-") + ")'" + b.r.name + "'" + (b.r.gameObject.activeInHierarchy ? "" : "비활성") + (b.r.enabled ? "" : "꺼짐");
                        tieKinds.TryGetValue(kind, out int c); tieKinds[kind] = c + 1;
                    }
                i = j;
            }
            o.Add("내림이 난 동점 묶음의 맡지 않은 렌더러: " + Join(tieKinds));
            int shown = 0;
            for (int i = 0; i < sort.Entries.Count && shown < 10; i++)
            {
                var en = sort.Entries[i];
                if (!en.demoted) continue;
                // 바로 옆의 맡지 않은 동점 렌더러
                string other = "";
                for (int j = i - 1; j <= i + 1; j += 2)
                {
                    if (j < 0 || j >= sort.Entries.Count) continue;
                    var b = sort.Entries[j];
                    if (b.owned >= 0) continue;
                    if (b.sortLayer == en.sortLayer && b.order == en.order && b.queue == en.queue && b.dist == en.dist)
                        other = $"{b.r.GetType().Name} '{b.r.name}' 셰이더 {(b.r.sharedMaterial != null && b.r.sharedMaterial.shader != null ? b.r.sharedMaterial.shader.name : "-")}";
                }
                o.Add($"  내림 예: '{en.r.name}' 층 {SortingLayer.IDToName(en.r.sortingLayerID)} 순서 {en.order} 거리 {en.dist:0.###}, 이웃: {other}");
                shown++;
            }
        }

        static string Join(Dictionary<string, int> d)
        {
            if (d.Count == 0) return "없음";
            return string.Join(", ", d.OrderByDescending(kv => kv.Value).Select(kv => kv.Key + " " + kv.Value));
        }
    }
}
