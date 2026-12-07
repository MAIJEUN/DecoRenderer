using System;
using HarmonyLib;
using UnityEngine;

namespace DecoRenderer
{
    /// <summary>
    /// 게임의 재질 누수 고침. 장식은 블렌드 모드를 None으로 정할 때 메시 렌더러용 재질을 HideAndDontSave로 만드는데
    /// (scrVisualDecoration.SetBlendMode), 장식이 파괴될 때 지우지 않는다. HideAndDontSave 물체는 사용하지 않는 에셋 정리에도
    /// 걸리지 않으므로 레벨을 불러올 때마다 장식 수만큼 쌓인다(HELLO·Arche·Black Knife를 오가면 Material 22k → 119k,
    /// 모드 켬·끔 같음). 장식이 파괴될 때 그 재질도 지운다. 실패하면 아무것도 하지 않는다.
    /// </summary>
    public static class LeakFix
    {
        static AccessTools.FieldRef<scrVisualDecoration, Material> matRef;
        public static int Destroyed;

        public static void Patch(HarmonyLib.Harmony h)
        {
            try
            {
                var f = AccessTools.Field(typeof(scrVisualDecoration), "meshRendererMat");
                var m = AccessTools.Method(typeof(scrVisualDecoration), "OnDestroy");
                if (f == null || m == null || f.FieldType != typeof(Material)) { Log.Info("재질 누수 고침: 대상 못 찾음, 끔"); return; }
                matRef = AccessTools.FieldRefAccess<scrVisualDecoration, Material>(f);
                h.Patch(m, postfix: new HarmonyMethod(typeof(LeakFix), nameof(OnDestroyPostfix)));
            }
            catch (Exception e) { matRef = null; Log.Error("재질 누수 고침 패치 실패, 끔", e); }
        }

        static void OnDestroyPostfix(scrVisualDecoration __instance)
        {
            if (matRef == null || Mod.Settings == null || !Mod.Settings.FixMaterialLeak) return;
            try
            {
                ref Material mat = ref matRef(__instance);
                if (mat == null) return;
                UnityEngine.Object.Destroy(mat);
                mat = null;
                Destroyed++;
            }
            catch (Exception e) { matRef = null; Log.Error("재질 누수 고침 실패, 끔", e); }
        }
    }
}
