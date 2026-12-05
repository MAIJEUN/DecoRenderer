using System;

namespace DecoRenderer
{
    /// <summary>로더(UMM·멜론)와 무관한 로그. 로더 진입점이 Sink를 채운다.</summary>
    internal static class Log
    {
        public static Action<string> Sink = Console.WriteLine;
        public static Action<string> ErrorSink = Console.WriteLine;

        public static void Info(string msg) => Sink?.Invoke(msg);
        public static void Error(string msg) => ErrorSink?.Invoke(msg);
        public static void Error(string where, Exception e) => ErrorSink?.Invoke(where + ": " + e);
    }
}
