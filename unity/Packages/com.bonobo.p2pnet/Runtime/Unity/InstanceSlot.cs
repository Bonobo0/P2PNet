using System;
using System.Net;
using System.Net.Sockets;
using UnityEngine;

namespace P2PNet
{
    /// <summary>
    /// 같은 기기에서 동시에 실행 중인 같은 앱 인스턴스를 구분하는 번호(0 = 첫 인스턴스).
    ///
    /// 같은 빌드를 두 개 띄우면 PlayerPrefs를 같이 쓰므로 게스트 기기 ID도 같아지고, 서버는 둘을 같은 계정으로 봅니다.
    /// 그러면 한쪽이 다른 쪽 룸에 참가할 때 서버가 "같은 계정의 재접속"으로 보고 이전 연결을 끊습니다.
    /// 인스턴스마다 다른 슬롯을 잡아서 슬롯별 기기 ID를 쓰게 합니다.
    ///
    /// 슬롯은 loopback TCP 포트를 listen해서 잡습니다. 프로세스가 끝나면(비정상 종료 포함) OS가 포트를 풀어 주므로 잠금 파일처럼
    /// 남는 일이 없고, Mono/IL2CPP 모두 같은 방식으로 동작합니다. 포트 범위는 앱 식별자로 정해서 다른 앱과 겹치지 않게 합니다.
    /// 포트를 다른 프로그램이 쓰고 있으면 다음 슬롯으로 넘어갑니다(그 경우 다른 게스트 계정을 쓰게 될 뿐입니다).
    /// </summary>
    internal static class InstanceSlot
    {
        /// <summary>시도할 슬롯 수. 모두 사용 중이면 <see cref="MaxSlots"/>를 돌려줍니다.</summary>
        public const int MaxSlots = 16;

        private const int PortRangeStart = 20000;
        private const int PortRangeSize = 20000;

        private static TcpListener _held; // 프로세스가 끝날 때까지 쥐고 있습니다.
        private static int _slot = -1;

        /// <summary>이 프로세스의 슬롯. 처음 부를 때 잡고 이후에는 같은 값을 돌려줍니다.</summary>
        public static int Current
        {
            get
            {
                if (_slot < 0) _slot = Claim(BasePort(Application.identifier + "|" + Application.productName), MaxSlots, out _held);
                return _slot;
            }
        }

        /// <summary>앱마다 다른 시작 포트 (basePort..basePort+MaxSlots-1).</summary>
        internal static int BasePort(string appKey)
        {
            uint hash = 2166136261;
            foreach (char c in appKey ?? string.Empty)
            {
                hash ^= c;
                hash *= 16777619;
            }
            return PortRangeStart + (int)(hash % (uint)(PortRangeSize - MaxSlots));
        }

        /// <summary>basePort부터 비어 있는 첫 포트를 listen합니다. 반환값은 슬롯 번호(모두 사용 중이면 count).</summary>
        internal static int Claim(int basePort, int count, out TcpListener listener)
        {
            for (int slot = 0; slot < count; slot++)
            {
                if (TryListen(basePort + slot, out listener)) return slot;
            }
            listener = null;
            return count;
        }

        internal static bool TryListen(int port, out TcpListener listener)
        {
            listener = new TcpListener(IPAddress.Loopback, port);
            try
            {
                // Windows는 기본 설정이면 다른 프로세스가 SO_REUSEADDR로 같은 포트를 가져갈 수 있으므로 막습니다.
                // (macOS/Linux는 listen 중인 포트를 다른 소켓이 listen할 수 없습니다.)
                if (Application.platform == RuntimePlatform.WindowsPlayer || Application.platform == RuntimePlatform.WindowsEditor)
                    listener.ExclusiveAddressUse = true;
                listener.Start(1);
                return true;
            }
            catch (SocketException)
            {
            }
            catch (Exception ex) when (ex is InvalidOperationException || ex is NotSupportedException || ex is UnauthorizedAccessException)
            {
            }
            try
            {
                listener.Stop();
            }
            catch (Exception)
            {
            }
            listener = null;
            return false;
        }
    }
}
