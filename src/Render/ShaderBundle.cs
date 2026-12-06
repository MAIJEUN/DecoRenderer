using System;
using System.IO;
using UnityEngine;

namespace DecoRenderer
{
    /// <summary>DLL에 내장한 셰이더 번들(unity/decorenderer.bundle)을 한 번만 불러온다.</summary>
    internal static class ShaderBundle
    {
        const string ResourceName = "DecoRenderer.bundle";
        static bool tried;
        static AssetBundle bundle;

        public static Shader Draw { get; private set; }
        public static ComputeShader Eval { get; private set; }
        /// <summary>조사용 단색 스텐실 셰이더(Diag). 없어도 렌더러는 돈다.</summary>
        public static Shader Probe { get; private set; }
        public static string Error { get; private set; }

        public static bool Ready => Draw != null && Eval != null;

        public static bool Load()
        {
            if (tried) return Ready;
            tried = true;
            try
            {
                if (!SystemInfo.supportsComputeShaders) { Error = "이 GPU·그래픽 API는 컴퓨트 셰이더를 지원하지 않음"; return false; }
                byte[] bytes;
                using (var s = typeof(ShaderBundle).Assembly.GetManifestResourceStream(ResourceName))
                {
                    if (s == null) { Error = "내장 번들 없음"; return false; }
                    bytes = new byte[s.Length];
                    int read = 0;
                    while (read < bytes.Length)
                    {
                        int n = s.Read(bytes, read, bytes.Length - read);
                        if (n <= 0) break;
                        read += n;
                    }
                }
                bundle = AssetBundle.LoadFromMemory(bytes);
                if (bundle == null) { Error = "번들 불러오기 실패"; return false; }
                Draw = bundle.LoadAsset<Shader>("Assets/Shaders/DecoDraw.shader");
                Eval = bundle.LoadAsset<ComputeShader>("Assets/Shaders/DecoEval.compute");
                Probe = bundle.LoadAsset<Shader>("Assets/Shaders/StencilProbe.shader");
                if (Draw == null || Eval == null) { Error = "번들 안에 셰이더 없음"; return false; }
                if (!Draw.isSupported) { Error = "그리기 셰이더가 이 그래픽 API에서 지원되지 않음 (" + SystemInfo.graphicsDeviceType + ")"; Draw = null; return false; }
                Log.Info($"셰이더 번들 불러옴: {SystemInfo.graphicsDeviceType}, 번들 {bytes.Length / 1024}KB");
                return true;
            }
            catch (Exception e)
            {
                Error = e.Message;
                Log.Error("셰이더 번들", e);
                return false;
            }
        }
    }
}
