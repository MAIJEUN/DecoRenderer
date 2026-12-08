using UnityEngine;

namespace DecoRenderer
{
    internal static class SettingsGui
    {
        static readonly string[] modeNames = { "장식은 안 끔", "시제품 대상만 끄기", "이미지 장식 전부 끄기" };

        // 측정용: 해상도를 절반으로 낮춰 GPU 병목인지 본다. 판 밖에서만 바꾼다.
        static int origW, origH;
        static bool halved;

        static void DrawHalfRes()
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label($"화면 {Screen.width}x{Screen.height}", GUILayout.Width(160));
            if (!halved)
            {
                if (GUILayout.Button("해상도 절반으로 (측정용)", GUILayout.Width(220)))
                {
                    origW = Screen.width; origH = Screen.height;
                    Screen.SetResolution(Mathf.Max(320, origW / 2), Mathf.Max(180, origH / 2), Screen.fullScreenMode);
                    halved = true;
                }
            }
            else if (GUILayout.Button($"원래 해상도로 ({origW}x{origH})", GUILayout.Width(220)))
            {
                Screen.SetResolution(origW, origH, Screen.fullScreenMode);
                halved = false;
            }
            GUILayout.EndHorizontal();
        }

        static void DrawRenderTest()
        {
            GUILayout.Label("<b>렌더러 (개발 중)</b>");
            bool on = GUILayout.Toggle(RenderTest.Running, " 1a 연결 시험: 화면 가운데에 GPU 사각형 64개 그리기");
            if (on != RenderTest.Running) RenderTest.SetEnabled(on);
            if (ShaderBundle.Error != null) GUILayout.Label("<color=#ff7777>셰이더 번들: " + ShaderBundle.Error + "</color>");
            var s = Mod.Settings;
            GUILayout.BeginHorizontal();
            s.PlanLog = GUILayout.Toggle(s.PlanLog, " 계획 기록: 맵을 불러올 때 맡을 장식·구간을 분석해 plan-log에 남기기");
            var mgr = scrDecorationManager.instance;
            if (mgr != null && mgr.allDecorations != null && mgr.allDecorations.Count > 0 && GUILayout.Button("지금 분석", GUILayout.Width(100)))
                RenderPlan.Run(Session.LevelName());
            GUILayout.EndHorizontal();
            foreach (var line in RenderPlan.LastSummary) GUILayout.Label("  " + line);
            bool mirror = GUILayout.Toggle(s.Mirror, " 미러 그리기 (1g): 맡은 장식을 GPU 경로로 그리고, 이동 이벤트도 GPU 구간으로 실행");
            if (mirror != s.Mirror) { s.Mirror = mirror; if (!mirror) MirrorRenderer.Stop(); }
            if (s.Mirror) s.Verify = GUILayout.Toggle(s.Verify, " 상태 비교: 원래 이동 이벤트·장식 계산도 같이 돌려 GPU 구간 결과와 비교 (느려짐, 판 시작 전에 켜야 함, 이때만 Ctrl+F9로 원래 그림 보기, Ctrl+F11로 같은 프레임 화면 비교)");
            if (s.Mirror)
            {
                GUILayout.BeginHorizontal();
                GUILayout.Label(s.MirrorMinOwned > 0 ? $"  자동 판정: 맡을 장식이 {s.MirrorMinOwned}개보다 적은 맵은 원래 경로" : "  자동 판정 끔: 맡을 장식이 있으면 항상 미러", GUILayout.Width(420));
                s.MirrorMinOwned = Mathf.RoundToInt(GUILayout.HorizontalSlider(s.MirrorMinOwned, 0f, 5000f, GUILayout.Width(200)) / 100f) * 100;
                GUILayout.EndHorizontal();
                if (!MirrorRenderer.Running && MirrorRenderer.SkipReason.Length > 0) GUILayout.Label("  지난 판: 미러 안 씀 (" + MirrorRenderer.SkipReason + ")");
            }
            if (s.Mirror) GUILayout.Label("  <color=#ffcc66>미러 그리기 중에는 상한 측정(장식 끄기)을 하지 않습니다. 맵을 다시 불러와야 쪽 배열이 미리 만들어집니다.</color>");
            if (MirrorRenderer.Status.Length > 0) GUILayout.Label("  " + MirrorRenderer.Status);
            if (MirrorRenderer.VerifyStatus.Length > 0) GUILayout.Label("  " + MirrorRenderer.VerifyStatus);
            if (MirrorRenderer.FrameDiffStatus.Length > 0) GUILayout.Label("  " + MirrorRenderer.FrameDiffStatus);
        }

        public static void Draw()
        {
            var s = Mod.Settings;
            GUILayout.Label("<b>상한 측정 (0단계, 측정용)</b> — 켬 판에서는 고른 것이 화면에서 사라집니다. 판정·소리·입력·행성 이동은 그대로입니다.");
            GUILayout.BeginHorizontal();
            GUILayout.Label("방식", GUILayout.Width(60));
            int m = GUILayout.SelectionGrid((int)s.Mode, modeNames, 3);
            GUILayout.EndHorizontal();
            if (m != (int)s.Mode) s.Mode = (UpperMode)m;
            s.Tiles = GUILayout.Toggle(s.Tiles, " 켬 판에 타일도 끄기 (타일 + 타일 모양 오브젝트 장식. 진짜 타일의 위치·이동은 그대로)");
            s.Abba = GUILayout.Toggle(s.Abba, " 판마다 자동으로 끔·켬·켬·끔 (같은 맵을 4판씩)");
            s.MultiTex = GUILayout.Toggle(s.MultiTex, " 조각마다 원본 텍스처 여러 장 (끄면 쪽 배열: 텍스처를 VRAM에 한 벌 더 둠, 다음 판부터)");
            s.FixMaterialLeak = GUILayout.Toggle(s.FixMaterialLeak, " 게임 재질 누수 고침 (레벨을 불러올 때마다 장식 재질이 쌓여 점점 느려지는 것을 막음)");
            s.LogFps = GUILayout.Toggle(s.LogFps, " 판마다 FPS 기록 (Mods/DecoRenderer/fps-log)");
            string onName = Session.Label(s.Mode, s.Tiles);
            if (!s.MeasureEnabled)
                GUILayout.Label("<color=#ffcc66>지금은 아무것도 끄지 않고 FPS만 기록합니다. 비교하려면 위에서 끌 것을 고르세요.</color>");
            else if (s.Abba)
                GUILayout.Label($"다음 판: <b>{(Session.NextIsOn ? "켬 (" + onName + ")" : "끔 (원래대로)")}</b> — 판마다 끔·켬·켬·끔 순서({Session.AbbaStep + 1}/4)");
            else
                GUILayout.Label($"다음 판: <b>켬 ({onName})</b>");
            DrawHalfRes();
            DrawRenderTest();
            if (Session.Recent.Count > 0)
            {
                GUILayout.Label("<b>최근 판</b>");
                foreach (var line in Session.Recent) GUILayout.Label(line);
            }
        }
    }
}
