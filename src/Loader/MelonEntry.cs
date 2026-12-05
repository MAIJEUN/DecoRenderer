#if MELON
using System.IO;
using MelonLoader;
using MelonLoader.Utils;
using UnityEngine;

[assembly: MelonInfo(typeof(DecoRenderer.MelonEntry), "DecoRenderer", "0.0.1", "MAIJEUN")]
[assembly: MelonGame("7th Beat Games", "A Dance of Fire and Ice")]

namespace DecoRenderer
{
    /// <summary>멜론로더 진입점. 설정 창 대신 settings.txt와, 판 밖에서 Ctrl+F8(방식 바꾸기)을 쓴다.</summary>
    public sealed class MelonEntry : MelonMod
    {
        public override void OnInitializeMelon()
        {
            Log.Sink = s => LoggerInstance.Msg(s);
            Log.ErrorSink = s => LoggerInstance.Error(s);
            var dir = Path.Combine(MelonEnvironment.UserDataDirectory, "DecoRenderer");
            Directory.CreateDirectory(dir);
            Mod.Init(dir);
            Mod.Enable();
        }

        public override void OnUpdate()
        {
            // 판 중의 키 입력은 게임 판정이 되므로 판 밖에서만 받는다.
            var c = scrController.instance;
            bool playing = c != null && c.gameworld && c.currentState == States.PlayerControl && !c.paused;
            if (playing) return;
            if (Input.GetKeyDown(KeyCode.F8) && (Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl)))
            {
                Mod.Settings.Mode = (UpperMode)(((int)Mod.Settings.Mode + 1) % 3);
                Mod.SaveSettings();
                Log.Info("상한 측정 방식: " + Mod.Settings.Mode);
            }
        }

        public override void OnDeinitializeMelon() => Mod.Disable();
    }
}
#endif
