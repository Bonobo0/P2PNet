using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace P2PNet.Tests
{
    /// <summary>
    /// Unity 호스트 + Unity 클라이언트(같은 프로세스의 NetworkManager 두세 개)를 실제 서버와 UDP로 연결해서
    /// NetworkAnimator / NetworkParticleSystem 상태가 스냅샷으로 전달되는지 확인합니다.
    /// Physics.Simulate는 전역이라 모든 피어가 SimulatePhysics = false로 돕니다.
    /// </summary>
    public partial class NetworkManagerPlayModeTests
    {
        private const uint FxPrefabId = 104;

        private readonly List<NetworkManager> _peers = new List<NetworkManager>();

        /// <summary>추가 Unity 피어: 자기 설정/콜백/기기 ID를 가진 NetworkManager. TearDown에서 호스트보다 먼저 정리됩니다.</summary>
        private (NetworkManager Manager, TestGameCallbacks Game) CreatePeer(string name, NetworkObject fxTemplate)
        {
            var config = NetworkConfig.CreateDefault();
            config.ServerUrl = TestServer.Url;
            config.AppKey = TestServer.AppKey;
            config.ConnectTimeoutSeconds = 15;
            config.LogLevel = P2PLogLevel.Warning;
            config.SimulatePhysics = false;
            _created.Add(config);

            var go = new GameObject(name);
            _created.Add(go);
            var game = go.AddComponent<TestGameCallbacks>();
            var manager = go.AddComponent<NetworkManager>();
            manager.Config = config;
            manager.DeviceId = DeviceIdentity.NewDeviceId();
            manager.DisplayName = name;
            manager.Prefabs.Register(fxTemplate, FxPrefabId);
            _peers.Add(manager);
            return (manager, game);
        }

        private void ShutdownPeers()
        {
            foreach (var peer in _peers)
                if (peer != null) peer.Shutdown();
            _peers.Clear();
        }

        private static NetworkObject FindIn(NetworkManager manager, uint prefabId)
        {
            foreach (var obj in manager.SpawnedObjects)
                if (obj != null && obj.PrefabId == prefabId) return obj;
            return null;
        }

#if UNITY_EDITOR
        /// <summary>Speed(float), Grounded(bool), Combo(int), Jump(trigger). Idle → Jumping은 Jump 트리거로 바로 전이합니다.</summary>
        private RuntimeAnimatorController CreateFxController()
        {
            var controller = new UnityEditor.Animations.AnimatorController { name = "NetFxController" };
            controller.AddLayer("Base");
            controller.AddParameter("Speed", AnimatorControllerParameterType.Float);
            controller.AddParameter("Grounded", AnimatorControllerParameterType.Bool);
            controller.AddParameter("Combo", AnimatorControllerParameterType.Int);
            controller.AddParameter("Jump", AnimatorControllerParameterType.Trigger);
            var machine = controller.layers[0].stateMachine;
            var idle = machine.AddState("Idle");
            var jumping = machine.AddState("Jumping");
            machine.defaultState = idle;
            var toJump = idle.AddTransition(jumping);
            toJump.AddCondition(UnityEditor.Animations.AnimatorConditionMode.If, 0, "Jump");
            toJump.hasExitTime = false;
            toJump.duration = 0f;
            _created.Add(controller);
            return controller;
        }

        /// <summary>NetworkObject + Animator/NetworkAnimator + ParticleSystem/NetworkParticleSystem. 컴포넌트 순서가 상태 레이아웃입니다.</summary>
        private NetworkObject CreateFxTemplate(RuntimeAnimatorController controller)
        {
            var go = new GameObject("TestFx");
            go.SetActive(false);
            Object.DontDestroyOnLoad(go); // 활성 씬 밖에 둬야 씬 오브젝트로 잡히지 않습니다.
            _created.Add(go);
            var obj = go.AddComponent<NetworkObject>();
            go.AddComponent<Animator>().runtimeAnimatorController = controller;
            go.AddComponent<NetworkAnimator>();

            var particles = go.AddComponent<ParticleSystem>();
            particles.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            var main = particles.main;
            main.playOnAwake = false;
            main.loop = true;
            main.startLifetime = 60f; // 테스트 동안 입자가 사라지지 않게
            var emission = particles.emission;
            emission.rateOverTime = 0f; // Emit으로만 입자를 냅니다(개수로 이벤트 횟수를 셉니다).
            go.AddComponent<NetworkParticleSystem>();
            return obj;
        }

        private static bool InState(Animator animator, string state) =>
            animator != null && animator.isActiveAndEnabled && animator.GetCurrentAnimatorStateInfo(0).IsName(state);

        /// <summary>
        /// 호스트가 바꾼 Animator 파라미터/트리거와 파티클 Play/Emit/Stop이 UDP 스냅샷으로 클라이언트에 한 번씩 적용되고,
        /// 늦게 참가한 클라이언트는 트리거와 지난 Emit 없이 현재 레이어 상태와 재생 중인 루프 파티클만 이어받습니다.
        /// </summary>
        [UnityTest]
        public IEnumerator UnityHost_UnityClients_AnimatorAndParticles_ReplicateOverTheNetwork()
        {
            TestServer.Require();
            CreateManager();
            _config.SimulatePhysics = false;
            var fx = CreateFxTemplate(CreateFxController());
            _manager.Prefabs.Register(fx, FxPrefabId);
            var physicsMode = Physics.simulationMode;

            yield return WaitTask(_manager.CreateRoomAsync(new CreateRoomOptions { Name = "fx-host", IsVisible = false }), "CreateRoomAsync");
            Assert.IsTrue(_manager.IsHost);
            Assert.AreEqual(physicsMode, Physics.simulationMode, "SimulatePhysics = false must leave the physics mode alone");

            var client = CreatePeer("FxClient", fx);
            yield return WaitTask(client.Manager.JoinRoomAsync(_manager.Room.Code), "client JoinRoomAsync");
            Assert.IsTrue(client.Manager.IsClient);
            // Unity ↔ Unity도 loopback에서는 홀펀칭된 직접 UDP 연결이어야 합니다.
            var link = client.Manager.Connection.Links.HostLink;
            Assert.IsNotNull(link);
            Assert.That(link.Type, Is.EqualTo(LinkType.DirectInternal).Or.EqualTo(LinkType.DirectExternal), $"host link is {link}");

            var hostObj = _manager.Spawn(fx);
            var hostAnimator = hostObj.GetComponent<Animator>();
            var hostNetAnimator = hostObj.GetComponent<NetworkAnimator>();
            var hostParticles = hostObj.GetComponent<ParticleSystem>();
            var hostFx = hostObj.GetComponent<NetworkParticleSystem>();

            NetworkObject proxy = null;
            yield return WaitFor(() => (proxy = FindIn(client.Manager, FxPrefabId)) != null, "fx object instantiated on the client");
            Assert.AreNotSame(hostObj, proxy);
            Assert.IsTrue(proxy.IsProxy);
            Assert.IsFalse(proxy.IsSimulated);
            Assert.AreEqual(hostObj.Id, proxy.Id);
            var proxyAnimator = proxy.GetComponent<Animator>();
            var proxyParticles = proxy.GetComponent<ParticleSystem>();
            var proxyFx = proxy.GetComponent<NetworkParticleSystem>();
            yield return WaitFor(() => InState(proxyAnimator, "Idle"), "client animator starts in Idle");
            Assert.IsFalse(proxyParticles.isPlaying);
            Assert.AreEqual(0, proxyParticles.particleCount);

            // ---- 호스트: 파라미터 + 트리거 + 파티클 재생/방출 (한 프레임에 모두) ----
            hostAnimator.SetFloat("Speed", 2.5f);
            hostAnimator.SetBool("Grounded", true);
            hostAnimator.SetInteger("Combo", 3);
            hostNetAnimator.SetTrigger("Jump");
            hostFx.Play();
            hostFx.Emit(5);
            Assert.AreEqual(5, hostParticles.particleCount);

            yield return WaitFor(() => InState(proxyAnimator, "Jumping"), "Jump trigger drives the client animator to Jumping");
            Assert.IsTrue(InState(hostAnimator, "Jumping"));
            Assert.AreEqual(2.5f, proxyAnimator.GetFloat("Speed"));
            Assert.IsTrue(proxyAnimator.GetBool("Grounded"));
            Assert.AreEqual(3, proxyAnimator.GetInteger("Combo"));

            yield return WaitFor(() => proxyParticles.particleCount == 5, "Emit(5) reaches the client");
            Assert.IsTrue(proxyParticles.isPlaying);
            Assert.AreNotEqual(0u, hostFx.Seed);
            Assert.AreEqual(hostFx.Seed, proxyFx.Seed);
            Assert.AreEqual(hostParticles.randomSeed, proxyParticles.randomSeed, "both peers play with the same seed");

            // 이후 스냅샷들이 같은 카운터를 다시 실어 와도 트리거/Emit은 한 번만 실행됩니다.
            // (Jumping에서 나가는 전이가 없으므로 트리거가 다시 걸리면 Jump가 켜진 채로 남습니다.)
            float until = Time.realtimeSinceStartup + 0.5f;
            while (Time.realtimeSinceStartup < until)
            {
                yield return null;
                Assert.IsFalse(proxyAnimator.GetBool("Jump"), "the trigger must fire only once on the client");
                Assert.AreEqual(5, proxyParticles.particleCount, "Emit must run only once on the client");
            }

            // 두 번째 Emit은 개수까지 전달됩니다.
            hostFx.Emit(3);
            yield return WaitFor(() => proxyParticles.particleCount == 8, "second Emit(3) reaches the client");

            // ---- 늦게 참가한 클라이언트 ----
            var late = CreatePeer("FxLateClient", fx);
            yield return WaitTask(late.Manager.JoinRoomAsync(_manager.Room.Code), "late JoinRoomAsync");
            NetworkObject lateObj = null;
            yield return WaitFor(() => (lateObj = FindIn(late.Manager, FxPrefabId)) != null, "fx object instantiated on the late client");
            var lateAnimator = lateObj.GetComponent<Animator>();
            var lateParticles = lateObj.GetComponent<ParticleSystem>();
            yield return WaitFor(() => InState(lateAnimator, "Jumping"), "late client jumps straight to the host's layer state");
            Assert.IsFalse(lateAnimator.GetBool("Jump"), "a trigger from before joining is not replayed");
            Assert.AreEqual(2.5f, lateAnimator.GetFloat("Speed"));
            Assert.IsTrue(lateAnimator.GetBool("Grounded"));
            Assert.AreEqual(3, lateAnimator.GetInteger("Combo"));
            Assert.IsTrue(lateParticles.isPlaying, "a looping effect that is playing is restored");
            Assert.AreEqual(hostParticles.randomSeed, lateParticles.randomSeed);
            Assert.AreEqual(0, lateParticles.particleCount, "one-shot emits from before joining are not replayed");

            // ---- 파라미터 변경과 Stop은 두 클라이언트 모두에 전달됩니다 ----
            hostAnimator.SetFloat("Speed", 0.5f);
            hostAnimator.SetBool("Grounded", false);
            hostFx.Stop();
            Assert.IsFalse(hostParticles.isEmitting);
            yield return WaitFor(() => !proxyParticles.isEmitting && !lateParticles.isEmitting, "Stop reaches both clients");
            yield return WaitFor(() => proxyAnimator.GetFloat("Speed") == 0.5f && lateAnimator.GetFloat("Speed") == 0.5f,
                "Speed change reaches both clients");
            Assert.IsFalse(proxyAnimator.GetBool("Grounded"));
            Assert.IsFalse(lateAnimator.GetBool("Grounded"));
            Assert.AreEqual(8, proxyParticles.particleCount, "StopEmitting keeps live particles");
            Assert.IsTrue(InState(proxyAnimator, "Jumping") && InState(lateAnimator, "Jumping"));

            // 클라이언트가 떠나면 호스트에서 OnPlayerLeft가 오고, 오브젝트는 남습니다.
            var lateGone = late.Manager.LocalPlayer;
            late.Manager.Shutdown();
            yield return WaitFor(() => _game.Left.Contains(lateGone), "OnPlayerLeft for the late client");
            Assert.IsNotNull(FindIn(_manager, FxPrefabId));
            Assert.AreEqual(physicsMode, Physics.simulationMode);
        }
#endif
    }
}
