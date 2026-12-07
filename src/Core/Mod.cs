using System;
using HarmonyLib;
using UnityEngine;

namespace DecoRenderer
{
    /// <summary>로더와 무관한 모드 본체. 로더 진입점은 Init·Enable·Disable·DrawGui만 부른다.</summary>
    internal static class Mod
    {
        public const string Id = "DecoRenderer";
        public static string Dir;
        public static Settings Settings;
        public static bool Enabled;

        static HarmonyLib.Harmony harmony;
        static GameObject runnerObj;

        public static void Init(string modDir)
        {
            Dir = modDir;
            Settings = Settings.Load(modDir);
        }

        /// <summary>패치가 모두 성공했는지. 실패하면 전부 되돌리므로 미러 그리기도 시작하지 않는다.</summary>
        public static bool Patched;

        public static void Enable()
        {
            if (Enabled) return;
            harmony = new HarmonyLib.Harmony(Id);
            LeakFix.Patch(harmony);
            try
            {
                UpperBound.Patch(harmony);
                RenderPlan.Patch(harmony);
                MirrorRenderer.Patch(harmony);
                Patched = true;
            }
            catch (Exception e)
            {
                Log.Error("패치 실패, 상한 측정과 미러 그리기는 꺼진다", e);
                Patched = false;
                Unpatch();
            }
            runnerObj = new GameObject("DecoRenderer.Runner");
            UnityEngine.Object.DontDestroyOnLoad(runnerObj);
            runnerObj.hideFlags = HideFlags.HideAndDontSave;
            runnerObj.AddComponent<Runner>();
            Enabled = true;
        }

        public static void Disable()
        {
            if (!Enabled) return;
            Enabled = false;
            Session.Abort();
            UpperBound.End();
            TileHide.End();
            RenderTest.SetEnabled(false);
            RenderPlan.Clear();
            if (runnerObj != null) UnityEngine.Object.Destroy(runnerObj);
            runnerObj = null;
            Patched = false;
            Unpatch();
            harmony = null;
        }

        // UMM과 멜론의 Harmony 판이 달라 둘 다 있는 API만 쓴다.
        static void Unpatch()
        {
            if (harmony == null) return;
            foreach (var m in System.Linq.Enumerable.ToList(harmony.GetPatchedMethods()))
                harmony.Unpatch(m, HarmonyPatchType.All, harmony.Id);
        }

        public static void DrawGui() => SettingsGui.Draw();
        public static void SaveSettings() => Settings?.Save();
    }

    /// <summary>매 프레임 판 상태를 본다. 다른 스크립트보다 늦게 돌도록 실행 순서를 크게 둔다.</summary>
    [DefaultExecutionOrder(32000)]
    internal sealed class Runner : MonoBehaviour
    {
        void Start() => Log.Info("러너 시작");

        void Update()
        {
            try { Session.Tick(); }
            catch (Exception e) { Log.Error("Session.Tick", e); Session.Abort(); }
        }

        void OnDestroy()
        {
            Session.Abort();
            UpperBound.End();
            TileHide.End();
        }
    }
}
