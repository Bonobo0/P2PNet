using System;

namespace P2PNet
{
    public enum P2PLogLevel
    {
        Debug = 0,
        Info = 1,
        Warning = 2,
        Error = 3,
    }

    /// <summary>
    /// Core 로깅. 기본값은 출력하지 않습니다. Unity 계층은 Debug.Log로, CLI는 콘솔로 연결합니다.
    /// </summary>
    public static class P2PLog
    {
        public static Action<P2PLogLevel, string> Sink;
        public static P2PLogLevel MinLevel = P2PLogLevel.Info;

        public static void Debug(string message) => Write(P2PLogLevel.Debug, message);
        public static void Info(string message) => Write(P2PLogLevel.Info, message);
        public static void Warning(string message) => Write(P2PLogLevel.Warning, message);
        public static void Error(string message) => Write(P2PLogLevel.Error, message);

        public static void Write(P2PLogLevel level, string message)
        {
            if (level < MinLevel) return;
            var sink = Sink;
            if (sink == null) return;
            try
            {
                sink(level, message);
            }
            catch
            {
                // 로깅 실패가 네트워크 루프를 멈추지 않게 합니다.
            }
        }
    }
}
