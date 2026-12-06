using System;
using System.Collections.Generic;
using System.Linq;
using DG.Tweening;
using DG.Tweening.Core.Easing;
using HarmonyLib;
using UnityEngine;

namespace DecoRenderer
{
    /// <summary>
    /// 1e: 장식 이동 이벤트를 구간 기록으로 실행한다(설계 결정 1·2).
    /// - 게임이 ffxMoveDecorationsPlus.StartEffect를 부르는 순간(게임이 정한 그대로) 맡은 대상의 속성마다 구간 {시작값, 변화량, 끝값, 탐침}을 쓴다.
    /// - 탐침: 같은 길이·같은 이징으로 0→1을 트윈하는 진짜 DOTween 트윈 하나. 대상이 몇 개든 이벤트당 하나다.
    ///   시작 프레임·일시정지·피치·Goto(체크포인트)·Kill은 DOTween이 원래대로 처리한다.
    /// - 시작값 규칙: 원래 코드는 같은 (장식, 속성)의 이전 트윈을 Kill(complete: true)로 끝값까지 보낸 뒤 현재 값을 시작값으로 잡는다.
    ///   그래서 새 구간의 시작값은 이전 구간의 "끝났을 때 값"이다.
    /// - 탐침이 끝나면 대상의 끝값을 확정하고 C# 상태 필드에도 넣는다(게임의 다른 코드와 원래 경로 되돌리기용).
    /// 상태 비교 모드에서는 원래 실행도 그대로 둔다. 구간은 같이 기록하고 C# 상태는 원래 실행만 쓴다.
    /// </summary>
    internal sealed partial class MirrorRenderer
    {
        sealed class Slot
        {
            public int index;
            public Tween tween;
            public readonly List<int> targets = new List<int>();
            public bool finished;
            public float ease1 = 1f;   // 끝까지 갔을 때 이징 값 (Kill(complete: true)일 때 OnComplete가 없는 트윈의 끝값 계산용)
            public ffxMoveDecorationsPlus mv;
        }

        sealed class MoveInfo { public int[] owned; public bool foreign; }

        float[] probeT = new float[256];
        readonly List<Slot> slots = new List<Slot>();
        readonly Stack<int> freeSlots = new Stack<int>();
        int slotHigh;
        readonly Dictionary<ffxMoveDecorationsPlus, MoveInfo> moveInfo = new Dictionary<ffxMoveDecorationsPlus, MoveInfo>();
        readonly Dictionary<ffxMoveDecorationsPlus, Tween> lastProbe = new Dictionary<ffxMoveDecorationsPlus, Tween>();
        // 미러 시작 전에 원래 코드가 만든 트윈(체크포인트 감기, 카운트다운 중 이벤트): 끝날 때까지 C# 값을 따라간다.
        struct RealTween { public int k; public TweenType type; public Tween tween; }
        readonly List<RealTween> realTweens = new List<RealTween>();
        int realKilled;
        static bool filterOwned;
        bool selfCall;
        int events, eventTargets;

        static void PatchEvents(HarmonyLib.Harmony h)
        {
            var self = typeof(MirrorRenderer);
            h.Patch(AccessTools.Method(typeof(ffxMoveDecorationsPlus), nameof(ffxMoveDecorationsPlus.StartEffect), new[] { typeof(scrPlanet) }),
                prefix: new HarmonyMethod(self, nameof(StartEffectPrefix)),
                finalizer: new HarmonyMethod(self, nameof(StartEffectFinalizer)));
            // 같은 인자의 제네릭 버전(GetTaggedDecorations<T>)이 있어 이름·인자만으로는 모호하다: 제네릭이 아닌 것을 고른다.
            var tagged = typeof(scrDecorationManager).GetMethods().FirstOrDefault(m => m.Name == nameof(scrDecorationManager.GetTaggedDecorations)
                && !m.IsGenericMethodDefinition && m.GetParameters().Length == 1 && m.GetParameters()[0].ParameterType == typeof(IEnumerable<string>));
            if (tagged == null) throw new MissingMethodException("scrDecorationManager.GetTaggedDecorations(IEnumerable<string>)");
            h.Patch(tagged, postfix: new HarmonyMethod(self, nameof(TaggedPostfix)));
            h.Patch(AccessTools.PropertyGetter(typeof(ffxMoveDecorationsPlus), "eventTweens"),
                postfix: new HarmonyMethod(self, nameof(EventTweensPostfix)));
            // 우리 경로 밖에서 장식 상태가 바뀌는 경우(재시작 Setup, 맵 불러오기 등)를 잡는 안전망
            void Post(string name, string post)
            {
                var m = AccessTools.Method(typeof(scrDecoration), name);
                if (m != null) h.Patch(m, postfix: new HarmonyMethod(self, post));
                else Log.Error("패치 대상 없음: scrDecoration." + name);
            }
            Post(nameof(scrDecoration.SetPosition), nameof(PosPostfix));
            Post(nameof(scrDecoration.SetParallaxOffsetX), nameof(POffPostfix));
            Post(nameof(scrDecoration.SetParallaxOffsetY), nameof(POffPostfix));
            Post(nameof(scrDecoration.SetParallax), nameof(ParPostfix));
            Post(nameof(scrDecoration.SetColor), nameof(ColPostfix));
            Post(nameof(scrDecoration.SetOpacity), nameof(OpacPostfix));
            foreach (var m in AccessTools.GetDeclaredMethods(typeof(scrDecoration)))
                if (m.Name == "Setup") h.Patch(m, postfix: new HarmonyMethod(self, nameof(SetupPostfix)));
        }

        // ---- 이동 이벤트 ----
        static bool StartEffectPrefix(ffxMoveDecorationsPlus __instance)
        {
            var m = inst;
            if (m == null) return true;
            try { return m.RunMove(__instance); }
            catch (Exception e)
            {
                Log.Error("이동 이벤트 처리 실패: 원래 경로로 돌아감", e);
                filterOwned = false;
                Stop();
                return true;
            }
        }

        static Exception StartEffectFinalizer(Exception __exception)
        {
            filterOwned = false;
            return __exception;
        }

        // 섞인 이벤트: 원래 실행은 맡지 않은 대상만 보게 한다.
        static void TaggedPostfix(ref IEnumerable<scrDecoration> __result)
        {
            var m = inst;
            if (!filterOwned || m == null || __result == null) return;
            var idx = m.index;
            __result = __result.Where(d => !(d is scrVisualDecoration v && idx.ContainsKey(v)));
        }

        // ScrubToTime(체크포인트·연습)과 Kill이 이 이벤트의 트윈을 찾을 때 탐침도 보이게 한다.
        static void EventTweensPostfix(ffxMoveDecorationsPlus __instance, ref IEnumerable<Tween> __result)
        {
            var m = inst;
            if (m == null || !m.lastProbe.TryGetValue(__instance, out var t) || t == null || !t.active) return;
            if (__result is List<Tween> l) l.Add(t);
            else __result = (__result ?? Enumerable.Empty<Tween>()).Concat(new[] { t }).ToList();
        }

        MoveInfo Info(ffxMoveDecorationsPlus mv)
        {
            if (moveInfo.TryGetValue(mv, out var info)) return info;
            var list = new List<int>();
            bool foreign = false;
            if (mv.targetTags != null)
                foreach (var d in plan.Manager.GetTaggedDecorations(mv.targetTags))
                    if (d is scrVisualDecoration v && index.TryGetValue(v, out int k)) list.Add(k);
                    else foreign = true;
            info = new MoveInfo { owned = list.ToArray(), foreign = foreign };
            moveInfo[mv] = info;
            return info;
        }

        /// <summary>원래 StartEffect를 돌릴지 돌려준다.</summary>
        bool RunMove(ffxMoveDecorationsPlus mv)
        {
            if (shutDown || mv.decManager != plan.Manager) return true;
            var info = Info(mv);
            if (info.owned.Length == 0) return true;
            // 원래 코드의 첫 조건: 이때는 원래도 아무것도 하지 않는다.
            var ctrl = ADOBase.controller;
            if (ctrl != null && ctrl.visualQuality == VisualQuality.Low && (ADOBase.isOfficialLevel || Persistence.forceVisualSettings) && !ADOBase.levelIsMikoSkip)
                return true;

            bool own = !verifyMode;
            bool skipOriginal = own && !info.foreign;
            if (!float.IsNaN(mv.targetScale)) mv.targetScaleV2 = new Vector2(mv.targetScale, mv.targetScale);
            float dur;
            if (skipOriginal) { mv.AdjustDurationForHardbake(); dur = mv.duration; }   // 원래가 안 돌므로 원래가 하던 대로 바꿔 둔다
            else dur = (bool)ADOBase.customLevel ? mv.duration : mv.duration / scrConductor.instance.song.pitch;   // 원래가 나중에 바꾼다

            events++;
            var slot = NewSlot(mv);
            bool tw = !mv.forceDontTweenMovement;
            bool place = (bool)ADOBase.customLevel && mv.movementTypeUsed && mv.movementType != DecPlacementType.LastPosition;
            Dictionary<string, TextureManager.CustomSprite> sprites = null;
            if (own && mv.imageFilenameUsed) sprites = scrDecorationManager.instance.imageHolder.customSprites;
            var owned = info.owned;
            for (int i = 0; i < owned.Length; i++)
            {
                int k = owned[i];
                var v = decos[k];
                if (v == null) continue;
                eventTargets++;
                if (place) v.SetPlacementType(mv.movementType);   // 상태 비교 모드에서는 원래가 같은 값으로 한 번 더 부른다
                int b = k * TR;
                if (tw)
                {
                    if (mv.positionUsed)
                    {
                        // 원래: LastPosition이면 이전 트윈을 끝내기 전의 현재 위치(진행 중 값)를 기준으로 쓴다.
                        Vector2 sp = mv.movementType == DecPlacementType.LastPosition ? new Vector2(Cur(b + Tr.PosX), Cur(b + Tr.PosY)) : v.startPos;
                        if (!float.IsNaN(mv.targetPos.x)) { KillReal(v, k, TweenType.PositionX); Seg(b + Tr.PosX, sp.x + mv.targetPos.x, slot, true); }
                        if (!float.IsNaN(mv.targetPos.y)) { KillReal(v, k, TweenType.PositionY); Seg(b + Tr.PosY, sp.y + mv.targetPos.y, slot, true); }
                    }
                    if (mv.parallaxOffsetUsed)
                    {
                        if (!float.IsNaN(mv.targetParallaxOffset.x)) { KillReal(v, k, TweenType.ParallaxOffsetX); Seg(b + Tr.POffX, mv.targetParallaxOffset.x, slot, true); }
                        if (!float.IsNaN(mv.targetParallaxOffset.y)) { KillReal(v, k, TweenType.ParallaxOffsetY); Seg(b + Tr.POffY, mv.targetParallaxOffset.y, slot, true); }
                    }
                    if (mv.pivotUsed)
                    {
                        if (!float.IsNaN(mv.targetPivot.x)) { KillReal(v, k, TweenType.PivotX); Seg(b + Tr.PivX, mv.targetPivot.x, slot, true); }
                        if (!float.IsNaN(mv.targetPivot.y)) { KillReal(v, k, TweenType.PivotY); Seg(b + Tr.PivY, mv.targetPivot.y, slot, true); }
                    }
                    if (mv.rotationUsed) { KillReal(v, k, TweenType.Rotation); Seg(b + Tr.Rot, mv.targetRot, slot, true); }
                    if (mv.scaleUsed)
                    {
                        // 크기 트윈은 OnComplete가 없다: 끝값 = 시작 + 변화량 × Ease(끝)
                        var e = mv.targetScaleV2;
                        if (!float.IsNaN(e.x)) { KillReal(v, k, TweenType.ScaleX); Seg(b + Tr.ScX, e.x, slot, false); }
                        if (!float.IsNaN(e.y)) { KillReal(v, k, TweenType.ScaleY); Seg(b + Tr.ScY, e.y, slot, false); }
                    }
                }
                if (mv.colorUsed)
                {
                    var c = mv.targetColor;
                    KillReal(v, k, TweenType.Color);
                    Seg(b + Tr.ColR, c.r, slot, true);
                    Seg(b + Tr.ColG, c.g, slot, true);
                    Seg(b + Tr.ColB, c.b, slot, true);
                    Seg(b + Tr.ColA, c.a, slot, true);
                }
                if (mv.opacityUsed) { KillReal(v, k, TweenType.Opacity); Seg(b + Tr.Opac, mv.targetOpacity, slot, true); }
                if (mv.parallaxUsed)
                {
                    var p = mv.targetParallax / 100f;   // 시차 배율 트윈도 OnComplete가 없다
                    KillReal(v, k, TweenType.Parallax);
                    Seg(b + Tr.ParX, p.x, slot, false);
                    Seg(b + Tr.ParY, p.y, slot, false);
                }
                if (own) ApplyInstant(mv, v, k, sprites);
            }

            if (slot.targets.Count == 0) FreeSlot(slot);
            else
            {
                if (dur > 0f) slot.ease1 = EaseManager.Evaluate(mv.ease, null, dur, dur, DOTween.defaultEaseOvershootOrAmplitude, DOTween.defaultEasePeriod);
                var s = slot;
                var t = DOTween.To(() => 0f, x => probeT[s.index] = x, 1f, dur).SetEase(mv.ease);
                t.OnComplete(() => FinishSlot(s, true));
                t.OnKill(() => FinishSlot(s, false));
                s.tween = t;
                lastProbe[mv] = t;
                t.Done();   // 길이 0이면 원래처럼 그 자리에서 끝난다
            }

            if (!own) return true;
            if (info.foreign) { filterOwned = true; return true; }
            return false;
        }

        // 원래 이벤트의 즉시 적용 속성. 원래와 같은 게임 함수를 부른다.
        void ApplyInstant(ffxMoveDecorationsPlus mv, scrVisualDecoration v, int k, Dictionary<string, TextureManager.CustomSprite> sprites)
        {
            selfCall = true;
            try
            {
                if (mv.visibleUsed) v.SetVisible(mv.visible && !v.forceHide);
                if (mv.depthUsed) v.SetDepth(mv.targetDepth);
                if (mv.imageFilenameUsed)
                {
                    TextureManager.CustomSprite cs = null;
                    if (sprites != null) sprites.TryGetValue(mv.targetImageFilename ?? string.Empty, out cs);
                    v.SetSprite(cs, false);
                }
                if (mv.originalSizeUsed) v.SetTextureScaleMultiplier(mv.targetOriginalSize);
                if (mv.cropPivotOffsetUsed)
                {
                    v.croppedPivotOffset = mv.targetCropPivotOffset / 100f;
                    v.SetPosition(v.pivotPosVec, v.pivotOffsetVec);
                }
                if (mv.smoothingUsed)
                {
                    v.smoothing = mv.targetSmoothing;
                    v.SetSprite(null, true);
                }
            }
            finally { selfCall = false; }
            MarkStatic(k);
        }

        // ---- 구간 ----
        float Cur(int idx)
        {
            int p = probeOf[idx];
            var t = trk[idx];
            return p < 0 ? t.end : t.start + t.change * probeT[p];
        }

        // 이전 트윈을 Kill(complete: true)로 끝냈을 때의 값
        float CompleteVal(int idx)
        {
            int p = probeOf[idx];
            var t = trk[idx];
            if (p < 0 || exactEnd[idx]) return t.end;
            return t.start + t.change * slots[p].ease1;
        }

        void Seg(int idx, float end, Slot slot, bool exact)
        {
            float start = CompleteVal(idx);
            trk[idx] = new TrackCell(start, end - start, end, slot.index);
            probeOf[idx] = slot.index;
            exactEnd[idx] = exact;
            slot.targets.Add(idx);
            MarkTrack(idx);
        }

        void SetConst(int idx, float val)
        {
            trk[idx] = new TrackCell(val, 0f, val, -1);
            probeOf[idx] = -1;
            MarkTrack(idx);
        }

        Slot NewSlot(ffxMoveDecorationsPlus mv)
        {
            int i;
            if (freeSlots.Count > 0) i = freeSlots.Pop();
            else
            {
                i = slotHigh++;
                if (slotHigh > probeT.Length) Array.Resize(ref probeT, probeT.Length * 2);
            }
            var s = new Slot { index = i, mv = mv };
            while (slots.Count <= i) slots.Add(null);
            slots[i] = s;
            probeT[i] = 0f;
            return s;
        }

        void FreeSlot(Slot s)
        {
            if (slots[s.index] == s) { slots[s.index] = null; freeSlots.Push(s.index); }
        }

        int LiveSlots() => slotHigh - freeSlots.Count;

        // 탐침이 끝남(complete) 또는 멈춤(kill): 아직 이 탐침을 쓰는 칸을 그 값으로 확정한다.
        void FinishSlot(Slot s, bool complete)
        {
            if (s.finished) return;
            s.finished = true;
            float tf = probeT[s.index];
            foreach (int idx in s.targets)
            {
                if (probeOf[idx] != s.index) continue;   // 뒤 이벤트가 이미 이어받음
                var t = trk[idx];
                float val = complete && exactEnd[idx] ? t.end : t.start + t.change * tf;
                SetConst(idx, val);
                if (!verifyMode) WriteCs(idx / TR, idx % TR, val);
            }
            FreeSlot(s);
            if (s.mv != null && lastProbe.TryGetValue(s.mv, out var lt) && lt == s.tween) lastProbe.Remove(s.mv);
        }

        void KillProbes()
        {
            var live = new List<Slot>();
            foreach (var s in slots) if (s != null && !s.finished) live.Add(s);
            foreach (var s in live)
            {
                try { if (s.tween != null && s.tween.active) s.tween.Kill(); } catch { }
                FinishSlot(s, false);
            }
        }

        // ---- 원래 코드가 만든 트윈 ----
        static int MaskOf(TweenType t)
        {
            switch (t)
            {
                case TweenType.Position: return (1 << Tr.PosX) | (1 << Tr.PosY);
                case TweenType.PositionX: return 1 << Tr.PosX;
                case TweenType.PositionY: return 1 << Tr.PosY;
                case TweenType.PivotX: return 1 << Tr.PivX;
                case TweenType.PivotY: return 1 << Tr.PivY;
                case TweenType.Rotation: return 1 << Tr.Rot;
                case TweenType.Scale: return (1 << Tr.ScX) | (1 << Tr.ScY);
                case TweenType.ScaleX: return 1 << Tr.ScX;
                case TweenType.ScaleY: return 1 << Tr.ScY;
                case TweenType.Color: return Tr.Color;
                case TweenType.Opacity: return 1 << Tr.Opac;
                case TweenType.Parallax: return Tr.Parallax;
                case TweenType.ParallaxOffsetX: return 1 << Tr.POffX;
                case TweenType.ParallaxOffsetY: return 1 << Tr.POffY;
            }
            return 0;
        }

        // 미러 시작 때 맡은 장식에 살아 있는 원래 트윈을 모은다(단독 모드만: 상태 비교 모드는 원래가 계속 처리한다).
        void CollectRealTweens()
        {
            if (verifyMode) return;
            for (int k = 0; k < n; k++)
            {
                var v = decos[k];
                if (v == null || v.eventTweens == null || v.eventTweens.Count == 0) continue;
                foreach (var kv in v.eventTweens)
                    if (kv.Value != null && kv.Value.active && MaskOf(kv.Key) != 0)
                        realTweens.Add(new RealTween { k = k, type = kv.Key, tween = kv.Value });
            }
        }

        // 매 프레임: 원래 트윈이 C# 필드에 쓴 값을 구간 표로 옮긴다. 끝난 트윈은 마지막 값을 한 번 읽고 뺀다.
        void FollowRealTweens()
        {
            for (int i = realTweens.Count - 1; i >= 0; i--)
            {
                var r = realTweens[i];
                bool alive = r.tween != null && r.tween.active;
                var v = decos[r.k];
                if (v != null) ResyncIdle(r.k, v, MaskOf(r.type));
                if (!alive) realTweens.RemoveAt(i);
            }
        }

        // 원래 코드처럼 같은 종류의 이전 트윈을 Kill(complete: true)로 끝값까지 보낸 뒤, 그 값을 구간 표에 넣는다.
        void KillReal(scrVisualDecoration v, int k, TweenType type)
        {
            if (verifyMode) return;
            var d = v.eventTweens;
            if (d == null || d.Count == 0 || !d.TryGetValue(type, out var t)) return;
            d.Remove(type);
            if (t != null && t.active) { t.Kill(complete: true); realKilled++; }
            ResyncIdle(k, v, MaskOf(type));
        }

        // 진행 중인 구간이 없는 속성만 C# 값으로 맞춘다.
        void ResyncIdle(int k, scrVisualDecoration v, int mask)
        {
            int b = k * TR;
            for (int tr = 0; tr < TR; tr++)
            {
                if ((mask & (1 << tr)) == 0) continue;
                int idx = b + tr;
                if (probeOf[idx] >= 0) continue;
                float val = ReadCs(v, tr);
                if (!(val == trk[idx].end)) SetConst(idx, val);
            }
        }

        // ---- C# 상태 필드 ----
        static float ReadCs(scrVisualDecoration v, int tr)
        {
            switch (tr)
            {
                case Tr.PosX: return v.pivotPosVec.x;
                case Tr.PosY: return v.pivotPosVec.y;
                case Tr.POffX: return v.parallaxOffset.x;
                case Tr.POffY: return v.parallaxOffset.y;
                case Tr.PivX: return v.pivotOffsetVec.x;
                case Tr.PivY: return v.pivotOffsetVec.y;
                case Tr.Rot: return v.rotAngle;
                case Tr.ScX: return v.scaleVec.x;
                case Tr.ScY: return v.scaleVec.y;
                case Tr.ColR: return v.color.r;
                case Tr.ColG: return v.color.g;
                case Tr.ColB: return v.color.b;
                case Tr.ColA: return v.color.a;
                case Tr.Opac: return v.opacity;
                case Tr.ParX: return v.parallax != null ? v.parallax.multiplier_x : 0f;
                case Tr.ParY: return v.parallax != null ? v.parallax.multiplier_y : 0f;
            }
            return 0f;
        }

        // 원래 트윈의 setter가 결국 쓰는 필드에 값을 넣는다(변환은 건드리지 않음: 렌더러는 꺼져 있고 되돌릴 때 한 번 갱신한다).
        static void WriteCs(scrVisualDecoration v, int tr, float val)
        {
            switch (tr)
            {
                case Tr.PosX: v.pivotPosVec.x = val; break;
                case Tr.PosY: v.pivotPosVec.y = val; break;
                case Tr.POffX: v.parallaxOffset.x = val; break;
                case Tr.POffY: v.parallaxOffset.y = val; break;
                case Tr.PivX: v.pivotOffsetVec.x = val; break;
                case Tr.PivY: v.pivotOffsetVec.y = val; break;
                case Tr.Rot: v.rotAngle = val; break;
                case Tr.ScX: v.scaleVec.x = val; break;
                case Tr.ScY: v.scaleVec.y = val; break;
                case Tr.ColR: v.color.r = val; ApplyColor(v); break;
                case Tr.ColG: v.color.g = val; ApplyColor(v); break;
                case Tr.ColB: v.color.b = val; ApplyColor(v); break;
                case Tr.ColA: v.color.a = val; ApplyColor(v); break;
                case Tr.Opac: v.opacity = val; ApplyColor(v); break;
                case Tr.ParX: if (v.parallax != null) v.parallax.multiplier_x = val; break;
                case Tr.ParY: if (v.parallax != null) v.parallax.multiplier_y = val; break;
            }
        }

        void WriteCs(int k, int tr, float val)
        {
            var v = decos[k];
            if (v != null) WriteCs(v, tr, val);
        }

        // scrVisualDecoration.ApplyColor와 같은 값 (stickToFloor 장식은 맡지 않으므로 바닥 투명도 배수는 1)
        static void ApplyColor(scrVisualDecoration v)
        {
            var c = v.color;
            colorRef(v) = new Color(c.r, c.g, c.b, c.a * v.opacity);
        }

        // ---- 안전망: 우리 경로 밖의 상태 변경 ----
        // 원래 트윈이 진행 중인 속성은 다음 트윈 갱신이 값을 덮어쓰므로 그대로 둔다. 진행 중이 아닌 속성만 C# 값으로 맞춘다.
        static void Resync(scrDecoration d, int mask)
        {
            var m = inst;
            if (m == null || m.selfCall || m.verifyMode || m.shutDown) return;
            if (!(d is scrVisualDecoration v) || !m.index.TryGetValue(v, out int k)) return;
            m.ResyncIdle(k, v, mask);
            m.MarkStatic(k);
        }

        static void PosPostfix(scrDecoration __instance) => Resync(__instance, Tr.Pos);
        static void POffPostfix(scrDecoration __instance) => Resync(__instance, (1 << Tr.POffX) | (1 << Tr.POffY));
        static void ParPostfix(scrDecoration __instance) => Resync(__instance, Tr.Parallax);
        static void ColPostfix(scrDecoration __instance) => Resync(__instance, Tr.Color);
        static void OpacPostfix(scrDecoration __instance) => Resync(__instance, 1 << Tr.Opac);
        static void SetupPostfix(scrDecoration __instance) => Resync(__instance, Tr.All);
    }
}
