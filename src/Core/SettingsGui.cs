using UnityEngine;

namespace DecoRenderer
{
    internal static class SettingsGui
    {
        static readonly string[] modeNames = { "끔 (원래대로)", "시제품 대상만 끄기", "이미지 장식 전부 끄기" };

        public static void Draw()
        {
            var s = Mod.Settings;
            GUILayout.Label("<b>상한 측정 (0단계, 측정용)</b> — 켜면 화면에서 장식이 사라집니다. 판정·소리·입력은 그대로입니다.");
            GUILayout.BeginHorizontal();
            GUILayout.Label("방식", GUILayout.Width(60));
            int m = GUILayout.SelectionGrid((int)s.Mode, modeNames, 3);
            GUILayout.EndHorizontal();
            if (m != (int)s.Mode) s.Mode = (UpperMode)m;
            s.Abba = GUILayout.Toggle(s.Abba, " 판마다 자동으로 끔·켬·켬·끔 (같은 맵을 4판씩)");
            s.LogFps = GUILayout.Toggle(s.LogFps, " 판마다 FPS 기록 (Mods/DecoRenderer/fps-log)");
            GUILayout.Label($"다음 판 방식: {Session.NextMode}");
            if (Session.Recent.Count > 0)
            {
                GUILayout.Label("<b>최근 판</b>");
                foreach (var line in Session.Recent) GUILayout.Label(line);
            }
        }
    }
}
