using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace DecoRenderer
{
    internal enum UpperMode
    {
        /// <summary>원래대로 그린다(기준 측정).</summary>
        Off = 0,
        /// <summary>시제품이 맡을 수 있는 이미지 장식만 끈다(현실적인 상한).</summary>
        Eligible = 1,
        /// <summary>히트박스 없는 이미지 장식을 전부 끈다(최대 상한).</summary>
        AllImages = 2,
    }

    /// <summary>
    /// 설정. UMM과 멜론이 같은 파일(settings.txt, 키=값)을 쓴다.
    /// </summary>
    internal sealed class Settings
    {
        /// <summary>판마다 기록을 남긴다.</summary>
        public bool LogFps = true;
        /// <summary>상한 측정 방식. ABBA가 켜져 있으면 B 판에 쓰는 방식이다.</summary>
        public UpperMode Mode = UpperMode.Off;
        /// <summary>켬 판에 타일 렌더러도 끈다.</summary>
        public bool Tiles = false;
        /// <summary>켬 판에 무엇이든 끄는지.</summary>
        public bool MeasureEnabled => Mode != UpperMode.Off || Tiles;
        /// <summary>판마다 끔·켬·켬·끔 순서로 자동으로 바꾼다.</summary>
        public bool Abba = true;
        /// <summary>곡 시작 뒤 이 초만큼은 요약에서 뺀다(곡 시작 끊김).</summary>
        public float WarmupSeconds = 1f;
        /// <summary>판이 시작될 때 렌더러 계획(1b)을 만들어 plan-log에 남긴다.</summary>
        public bool PlanLog = true;
        /// <summary>1c 미러 그리기: 원래 장식은 화면에만 끄고, 매 프레임 그 상태를 읽어 GPU로 그린다(검증용).</summary>
        public bool Mirror = false;
        /// <summary>쪽 배열 메모리 상한(MB).</summary>
        public int AtlasMaxMB = 1024;
        /// <summary>2c: 쪽 배열 대신 조각마다 원본 텍스처를 여러 장 붙여 그린다(VRAM에 텍스처를 두 벌 두지 않음).</summary>
        public bool MultiTex = true;
        /// <summary>2c: 조각 하나에 붙이는 텍스처 수 상한(1~16). 측정용.</summary>
        public int MultiTexSlots = 16;
        /// <summary>1d 상태 비교: 원래 장식 계산도 함께 돌리고 GPU 결과·CPU 식·실제 행렬을 비교한다.</summary>
        public bool Verify = false;
        /// <summary>1g 자동 판정: 맡을 장식이 이보다 적은 맵은 미러를 쓰지 않고 원래 경로로 둔다(0이면 항상 씀).</summary>
        public int MirrorMinOwned = 1000;
        /// <summary>게임의 재질 누수 고침: 장식이 파괴될 때 게임이 남기는 메시 렌더러 재질을 지운다.</summary>
        public bool FixMaterialLeak = true;

        string path;

        /// <summary>설정 하나를 이름으로 바꾸고 저장한다(설정 창 없이 바꿀 때: MCP invoke 등). 바꾼 뒤 값을 돌려준다.</summary>
        public static string Set(string name, string value)
        {
            var s = Mod.Settings;
            if (s == null) return "설정 없음";
            var f = typeof(Settings).GetField(name, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.IgnoreCase);
            if (f == null) return "없는 설정: " + name;
            object v;
            if (f.FieldType == typeof(bool)) v = bool.Parse(value);
            else if (f.FieldType == typeof(int)) v = int.Parse(value, CultureInfo.InvariantCulture);
            else if (f.FieldType == typeof(float)) v = float.Parse(value, NumberStyles.Float, CultureInfo.InvariantCulture);
            else if (f.FieldType.IsEnum) v = Enum.Parse(f.FieldType, value, true);
            else return "바꿀 수 없는 형식: " + f.FieldType.Name;
            f.SetValue(s, v);
            s.Save();
            Log.Info($"설정 바꿈: {f.Name}={v}");
            return f.Name + "=" + v;
        }

        public static Settings Load(string dir)
        {
            var s = new Settings { path = Path.Combine(dir, "settings.txt") };
            try
            {
                if (!File.Exists(s.path)) return s;
                var kv = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var raw in File.ReadAllLines(s.path))
                {
                    var line = raw.Trim();
                    if (line.Length == 0 || line[0] == '#') continue;
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    kv[line.Substring(0, eq).Trim()] = line.Substring(eq + 1).Trim();
                }
                if (kv.TryGetValue("LogFps", out var v)) bool.TryParse(v, out s.LogFps);
                if (kv.TryGetValue("Abba", out v)) bool.TryParse(v, out s.Abba);
                if (kv.TryGetValue("Tiles", out v)) bool.TryParse(v, out s.Tiles);
                if (kv.TryGetValue("PlanLog", out v)) bool.TryParse(v, out s.PlanLog);
                if (kv.TryGetValue("Mirror", out v)) bool.TryParse(v, out s.Mirror);
                if (kv.TryGetValue("AtlasMaxMB", out v)) int.TryParse(v, out s.AtlasMaxMB);
                if (kv.TryGetValue("MultiTex", out v)) bool.TryParse(v, out s.MultiTex);
                if (kv.TryGetValue("MultiTexSlots", out v)) int.TryParse(v, out s.MultiTexSlots);
                if (kv.TryGetValue("Verify", out v)) bool.TryParse(v, out s.Verify);
                if (kv.TryGetValue("MirrorMinOwned", out v)) int.TryParse(v, out s.MirrorMinOwned);
                if (kv.TryGetValue("FixMaterialLeak", out v)) bool.TryParse(v, out s.FixMaterialLeak);
                if (kv.TryGetValue("Mode", out v) && Enum.TryParse(v, true, out UpperMode m)) s.Mode = m;
                if (kv.TryGetValue("WarmupSeconds", out v)) float.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out s.WarmupSeconds);
            }
            catch (Exception e) { Log.Error("settings load", e); }
            return s;
        }

        public void Save()
        {
            try
            {
                File.WriteAllLines(path, new[]
                {
                    "# DecoRenderer 설정",
                    "LogFps=" + LogFps,
                    "Mode=" + Mode,
                    "Abba=" + Abba,
                    "Tiles=" + Tiles,
                    "PlanLog=" + PlanLog,
                    "Mirror=" + Mirror,
                    "AtlasMaxMB=" + AtlasMaxMB,
                    "MultiTex=" + MultiTex,
                    "MultiTexSlots=" + MultiTexSlots,
                    "Verify=" + Verify,
                    "MirrorMinOwned=" + MirrorMinOwned,
                    "FixMaterialLeak=" + FixMaterialLeak,
                    "WarmupSeconds=" + WarmupSeconds.ToString(CultureInfo.InvariantCulture),
                });
            }
            catch (Exception e) { Log.Error("settings save", e); }
        }
    }
}
