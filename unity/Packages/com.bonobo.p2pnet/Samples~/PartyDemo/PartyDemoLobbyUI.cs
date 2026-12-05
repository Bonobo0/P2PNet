using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;

namespace P2PNet.Samples.PartyDemo
{
    /// <summary>
    /// IMGUI 로비: 룸 만들기, 코드로 참가, 빠른 참가, 공개 룸 목록, 룸 정보(코드/멤버/링크/RTT).
    /// 버튼 동작은 public 메서드라 스크립트나 자동화에서도 부를 수 있습니다.
    /// 설정의 Mode가 Steam이면 같은 버튼이 Steam 로비로 동작하고, 서버 주소/비밀번호 대신 친구 초대 버튼이 나옵니다.
    /// </summary>
    public sealed class PartyDemoLobbyUI : NetworkCallbacks
    {
        private const string GameMode = "party-demo";

        public NetworkManager Manager;

        private string _serverUrl;
        private string _displayName = "";
        private string _code = "";
        private string _password = "";
        private string _status = "";
        private bool _busy;
        private List<RoomSummary> _rooms = new List<RoomSummary>();
        private Vector2 _scroll;
        private GUIStyle _codeStyle;
        private GUIStyle _labelStyle;

        public string Status => _status;
        public bool IsBusy => _busy;

        private void Start()
        {
            if (Manager == null) Manager = GetComponent<NetworkManager>();
            _serverUrl = Manager.Config.ServerUrl;
            _displayName = Manager.DisplayName ?? "";
        }

        // ---- 동작 ----

        public void CreateRoom(bool isPublic = true) => Run("Creating room", () => Manager.CreateRoomAsync(new CreateRoomOptions
        {
            Name = (string.IsNullOrWhiteSpace(_displayName) ? "Party" : _displayName.Trim()) + "'s room",
            IsVisible = isPublic,
            Password = Manager.IsSteamMode || string.IsNullOrEmpty(_password) ? null : _password, // Steam 모드는 비밀번호가 없습니다.
            Metadata = new Dictionary<string, string> { ["mode"] = GameMode },
        }));

        public void JoinRoom(string code) => Run("Joining " + code,
            () => Manager.JoinRoomAsync(code, Manager.IsSteamMode || string.IsNullOrEmpty(_password) ? null : _password));

        /// <summary>목록에서 고른 룸에 참가합니다(Steam 모드는 로비 ID로, Server 모드는 코드로).</summary>
        public void JoinRoom(RoomSummary room) => Run("Joining " + room.Name,
            () => Manager.JoinRoomAsync(room, Manager.IsSteamMode || string.IsNullOrEmpty(_password) ? null : _password));

        /// <summary>Steam 모드: 오버레이의 친구 초대 창을 엽니다(빌드에서만 뜸).</summary>
        public void InviteFriends()
        {
            if (!Manager.OpenSteamInviteDialog())
                _status = "The Steam overlay is not available here (it does not open in the editor)";
        }

        public void QuickJoin() => Run("Quick join", () => Manager.QuickJoinAsync(new QuickJoinOptions
        {
            Filter = new Dictionary<string, string> { ["mode"] = GameMode },
            CreateIfNone = new CreateRoomOptions { Name = "Quick party", Metadata = new Dictionary<string, string> { ["mode"] = GameMode } },
        }));

        public void RefreshRooms() => Run("Refreshing", async () =>
        {
            var page = await Manager.ListRoomsAsync(new RoomListQuery { Filter = new Dictionary<string, string> { ["mode"] = GameMode } });
            _rooms = page.Rooms;
        });

        public void Leave()
        {
            Manager.Shutdown();
            _status = "Left the room";
        }

        /// <summary>세션이 끝난 이유를 표시합니다(Leave 버튼은 위에서 이미 표시함).</summary>
        public override void OnShutdown(NetworkManager runner, ShutdownReason reason)
        {
            if (reason == ShutdownReason.Requested) return;
            _status = reason == ShutdownReason.Replaced
                ? "Session ended: the same account joined from another instance"
                : "Session ended: " + reason;
        }

        private async void Run(string what, Func<Task> action)
        {
            if (_busy) return;
            ApplySettings();
            _busy = true;
            _status = what + "...";
            try
            {
                await action();
                _status = Manager.IsRunning ? $"In room {Manager.Room?.Code}" : "Done";
            }
            catch (LobbyException ex)
            {
                _status = $"{what} failed: {ex.ErrorCode} ({ex.Message})";
            }
            catch (Exception ex)
            {
                _status = $"{what} failed: {ex.Message}";
                Debug.LogException(ex, this);
            }
            finally
            {
                _busy = false;
            }
        }

        private void ApplySettings()
        {
            if (Manager.IsRunning || Manager.IsStarting) return;
            if (Manager.IsSteamMode) return; // 이름과 계정은 Steam 것을 씁니다.
            if (!string.IsNullOrWhiteSpace(_serverUrl) && _serverUrl != Manager.Config.ServerUrl)
            {
                // 에셋을 직접 고치지 않도록 복사본을 씁니다.
                var config = Instantiate(Manager.Config);
                config.ServerUrl = _serverUrl.Trim();
                Manager.Config = config;
            }
            Manager.DisplayName = string.IsNullOrWhiteSpace(_displayName) ? null : _displayName.Trim();
        }

        // ---- IMGUI ----

        private void OnGUI()
        {
            if (Manager == null) return;
            _codeStyle ??= new GUIStyle(GUI.skin.label) { fontSize = 28, fontStyle = FontStyle.Bold };
            _labelStyle ??= new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, fontStyle = FontStyle.Bold };

            // 영역은 투명하게 두고 내용 높이만큼만 상자를 그립니다.
            GUILayout.BeginArea(new Rect(10, 10, 340, Screen.height - 20));
            GUILayout.BeginVertical(GUI.skin.box);
            if (Manager.IsRunning) DrawRoom();
            else DrawLobby();
            GUILayout.Space(6);
            GUILayout.Label(_status);
            GUILayout.EndVertical();
            GUILayout.EndArea();

            if (Manager.IsRunning) DrawNameTags();
        }

        private void DrawLobby()
        {
            GUILayout.Label("P2PNet Party Demo");
            GUI.enabled = !_busy;
            if (Manager.IsSteamMode)
            {
                GUILayout.Label("Mode: Steam (lobby + Steam Datagram Relay)");
            }
            else
            {
                GUILayout.Label("Server");
                _serverUrl = GUILayout.TextField(_serverUrl ?? "");
                GUILayout.Label("Name");
                _displayName = GUILayout.TextField(_displayName ?? "", 32);
                GUILayout.Label("Room password (optional)");
                _password = GUILayout.PasswordField(_password ?? "", '*', 64);
            }

            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Create room")) CreateRoom();
            if (GUILayout.Button("Private room")) CreateRoom(isPublic: false);
            if (GUILayout.Button("Quick join")) QuickJoin();
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            _code = GUILayout.TextField(_code ?? "", 8, GUILayout.Width(120)).ToUpperInvariant();
            if (GUILayout.Button("Join by code") && !string.IsNullOrWhiteSpace(_code)) JoinRoom(_code);
            GUILayout.EndHorizontal();

            GUILayout.Space(6);
            GUILayout.BeginHorizontal();
            GUILayout.Label($"Public rooms ({_rooms.Count})");
            if (GUILayout.Button("Refresh", GUILayout.Width(80))) RefreshRooms();
            GUILayout.EndHorizontal();
            _scroll = GUILayout.BeginScrollView(_scroll, GUILayout.Height(200));
            foreach (var room in _rooms)
            {
                GUILayout.BeginHorizontal();
                GUILayout.Label($"{room.Name}  {room.PlayerCount}/{room.MaxPlayers}{(room.HasPassword ? "  (locked)" : "")}");
                if (GUILayout.Button("Join", GUILayout.Width(50))) JoinRoom(room);
                GUILayout.EndHorizontal();
            }
            GUILayout.EndScrollView();
            GUI.enabled = true;
        }

        private void DrawRoom()
        {
            var room = Manager.Room;
            GUILayout.Label("Room code");
            GUILayout.Label(room?.Code ?? "-", _codeStyle);
            GUILayout.Label($"{(Manager.IsHost ? "Host" : "Client")}  tick {Manager.Tick.Raw}  objects {Manager.SpawnedObjects.Count}");
            if (!Manager.IsHost)
            {
                var link = Manager.Connection.Links.HostLink;
                GUILayout.Label($"Link to host: {(link == null ? "none" : link.Type.ToString())}  RTT {(link == null ? 0 : link.RttMs)} ms");
            }
            GUILayout.Space(4);
            GUILayout.Label("Players");
            if (room != null)
            {
                foreach (var member in room.Members.Values)
                {
                    string role = member.Player == room.Host ? "host" : member.Link.ToString();
                    string you = member.Player == Manager.LocalPlayer ? " (you)" : "";
                    GUILayout.Label($"  {member.DisplayName}{you}  [{role}]");
                }
            }
            GUILayout.Space(4);
            GUILayout.Label("Move: WASD / arrow keys / left stick   Emote: E / A button");
            if (Manager.IsSteamMode && GUILayout.Button("Invite Steam friends")) InviteFriends();
            if (GUILayout.Button("Leave")) Leave();
        }

        private void DrawNameTags()
        {
            var camera = Camera.main;
            if (camera == null) return;
            foreach (var obj in Manager.SpawnedObjects)
            {
                if (obj == null || !obj.InputAuthority.IsValid) continue; // 플레이어 캐릭터만
                var screen = camera.WorldToScreenPoint(obj.transform.position + Vector3.up * 1.4f);
                if (screen.z <= 0) continue;
                string name = Manager.GetPlayerName(obj.InputAuthority) ?? obj.InputAuthority.ToString();
                GUI.Label(new Rect(screen.x - 80, Screen.height - screen.y - 12, 160, 24), name, _labelStyle);
            }
        }
    }
}
