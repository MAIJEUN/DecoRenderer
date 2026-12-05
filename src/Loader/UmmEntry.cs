#if UMM
using System;
using UnityModManagerNet;

namespace DecoRenderer
{
    public static class UmmEntry
    {
        public static bool Load(UnityModManager.ModEntry entry)
        {
            Log.Sink = entry.Logger.Log;
            Log.ErrorSink = entry.Logger.Error;
            Mod.Init(entry.Path);
            entry.OnToggle = (e, on) =>
            {
                try { if (on) Mod.Enable(); else Mod.Disable(); return true; }
                catch (Exception ex) { Log.Error("토글", ex); return false; }
            };
            entry.OnGUI = _ => Mod.DrawGui();
            entry.OnSaveGUI = _ => Mod.SaveSettings();
            return true;
        }
    }
}
#endif
