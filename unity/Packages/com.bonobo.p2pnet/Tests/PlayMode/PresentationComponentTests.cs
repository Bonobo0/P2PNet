using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace P2PNet.Tests
{
    /// <summary>
    /// NetworkAnimator / NetworkParticleSystem의 상태 전달 (네트워크 없이 상태 바이트를 직접 넘김).
    /// 스폰되지 않은 오브젝트는 "권한 쪽처럼 기록하고, 받으면 프록시처럼 적용"합니다.
    /// </summary>
    public class PresentationComponentTests
    {
        private readonly List<Object> _created = new List<Object>();

        [TearDown]
        public void TearDown()
        {
            foreach (var obj in _created)
                if (obj != null) Object.Destroy(obj);
            _created.Clear();
        }

        private static byte[] StateOf(NetworkObject obj)
        {
            var writer = new BitWriter();
            obj.WriteState(writer);
            return writer.ToArray();
        }

#if UNITY_EDITOR
        private RuntimeAnimatorController CreateController()
        {
            var controller = new UnityEditor.Animations.AnimatorController { name = "TestController" };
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

        private (NetworkObject Obj, Animator Animator, NetworkAnimator Net) CreateAnimated(string name, RuntimeAnimatorController controller)
        {
            var go = new GameObject(name);
            _created.Add(go);
            var animator = go.AddComponent<Animator>();
            animator.runtimeAnimatorController = controller;
            var obj = go.AddComponent<NetworkObject>();
            var net = go.AddComponent<NetworkAnimator>();
            return (obj, animator, net);
        }

        [UnityTest]
        public IEnumerator Animator_ParametersTriggersAndLateJoinState_ReachTheProxy()
        {
            var controller = CreateController();
            var source = CreateAnimated("Source", controller);
            var proxy = CreateAnimated("Proxy", controller);
            yield return null; // Animator 초기화

            source.Animator.SetFloat("Speed", 3.5f);
            source.Animator.SetBool("Grounded", true);
            source.Animator.SetInteger("Combo", 2);
            source.Net.SetTrigger("Jump");

            // 첫 상태: 파라미터는 적용되고, 이미 지난 트리거는 다시 걸지 않습니다.
            proxy.Obj.ReadState(new BitReader(StateOf(source.Obj)), new Tick(1));
            Assert.AreEqual(3.5f, proxy.Animator.GetFloat("Speed"));
            Assert.IsTrue(proxy.Animator.GetBool("Grounded"));
            Assert.AreEqual(2, proxy.Animator.GetInteger("Combo"));
            Assert.IsFalse(proxy.Animator.GetBool("Jump"));

            // 그 뒤의 트리거는 한 번 걸립니다.
            yield return null;
            source.Net.SetTrigger("Jump");
            proxy.Obj.ReadState(new BitReader(StateOf(source.Obj)), new Tick(2));
            Assert.IsTrue(proxy.Animator.GetBool("Jump"));
            yield return null;
            yield return null;
            Assert.IsTrue(source.Animator.GetCurrentAnimatorStateInfo(0).IsName("Jumping"));

            // 늦게 참가한 프록시는 첫 상태에서 레이어 상태로 바로 이동합니다(트리거 없이).
            var late = CreateAnimated("Late", controller);
            yield return null;
            late.Obj.ReadState(new BitReader(StateOf(source.Obj)), new Tick(3));
            yield return null;
            Assert.IsTrue(late.Animator.GetCurrentAnimatorStateInfo(0).IsName("Jumping"));
        }
#endif

        private (NetworkObject Obj, ParticleSystem Particles, NetworkParticleSystem Net) CreateParticles(string name)
        {
            var go = new GameObject(name);
            _created.Add(go);
            var particles = go.AddComponent<ParticleSystem>();
            particles.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            var main = particles.main;
            main.playOnAwake = false;
            main.loop = true;
            var emission = particles.emission;
            emission.rateOverTime = 0f; // Emit으로만 입자를 냅니다.
            var obj = go.AddComponent<NetworkObject>();
            var net = go.AddComponent<NetworkParticleSystem>();
            return (obj, particles, net);
        }

        [UnityTest]
        public IEnumerator Particles_PlayEmitStop_ReplicateWithTheSameSeed()
        {
            var source = CreateParticles("Source");
            var proxy = CreateParticles("Proxy");
            yield return null;

            source.Net.Play();
            Assert.IsTrue(source.Particles.isPlaying);

            // 늦게 참가: 재생 중인 루프 파티클은 같은 seed로 바로 재생합니다.
            proxy.Obj.ReadState(new BitReader(StateOf(source.Obj)), new Tick(1));
            Assert.IsTrue(proxy.Particles.isPlaying);
            Assert.AreEqual(source.Net.Seed, proxy.Particles.randomSeed);
            Assert.AreEqual(source.Particles.randomSeed, proxy.Particles.randomSeed);

            source.Net.Emit(7);
            proxy.Obj.ReadState(new BitReader(StateOf(source.Obj)), new Tick(2));
            Assert.AreEqual(7, proxy.Particles.particleCount);

            // 같은 상태를 다시 받아도 다시 실행하지 않습니다.
            proxy.Obj.ReadState(new BitReader(StateOf(source.Obj)), new Tick(3));
            Assert.AreEqual(7, proxy.Particles.particleCount);

            source.Net.Stop();
            proxy.Obj.ReadState(new BitReader(StateOf(source.Obj)), new Tick(4));
            Assert.IsFalse(proxy.Particles.isEmitting);
        }
    }
}
