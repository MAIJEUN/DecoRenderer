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
            if (s.Mode == UpperMode.Off)
                GUILayout.Label("<color=#ffcc66>지금은 장식을 끄지 않고 FPS만 기록합니다. 비교하려면 위에서 끌 방식을 고르세요.</color>");
            else if (s.Abba)
                GUILayout.Label($"다음 판: <b>{(Session.NextMode == UpperMode.Off ? "끔 (원래대로)" : "켬 (장식 끔)")}</b> — 판마다 끔·켬·켬·끔 순서({Session.AbbaStep + 1}/4)");
            else
                GUILayout.Label("다음 판: <b>켬 (장식 끔)</b>");
            if (Session.Recent.Count > 0)
            {
                GUILayout.Label("<b>최근 판</b>");
                foreach (var line in Session.Recent) GUILayout.Label(line);
            }
        }
    }
}
