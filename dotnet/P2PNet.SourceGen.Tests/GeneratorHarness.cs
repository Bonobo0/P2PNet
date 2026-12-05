using System.Collections.Immutable;
using System.Reflection;
using System.Runtime.Loader;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace P2PNet.SourceGen.Tests;

/// <summary>
/// 생성기를 실제 Roslyn 컴파일에 돌려보는 도우미. Unity API는 필요한 만큼만 스텁으로 흉내 냅니다
/// (NetworkBehaviour의 생성 코드용 멤버, NetConversions, UnityEngine 값 타입). BitWriter/BitReader/RpcMeta는 진짜 Protocol/Core를 씁니다.
/// </summary>
internal static class GeneratorHarness
{
    /// <summary>Unity 계층 스텁. 시그니처는 Runtime/Unity의 실제 API와 같아야 합니다.</summary>
    public const string Stubs = """
        namespace UnityEngine
        {
            public struct Vector3 { public float x, y, z; public Vector3(float x, float y, float z) { this.x = x; this.y = y; this.z = z; } }
            public struct Vector2 { public float x, y; public Vector2(float x, float y) { this.x = x; this.y = y; } }
            public struct Quaternion { public float x, y, z, w; public Quaternion(float x, float y, float z, float w) { this.x = x; this.y = y; this.z = z; this.w = w; } }
            public struct Color { public float r, g, b, a; public Color(float r, float g, float b, float a) { this.r = r; this.g = g; this.b = b; this.a = a; } }
            public struct Color32 { public byte r, g, b, a; public Color32(byte r, byte g, byte b, byte a) { this.r = r; this.g = g; this.b = b; this.a = a; } }
            public struct Vector2Int { public int x, y; public Vector2Int(int x, int y) { this.x = x; this.y = y; } }
            public struct Vector3Int { public int x, y, z; public Vector3Int(int x, int y, int z) { this.x = x; this.y = y; this.z = z; } }
        }

        namespace P2PNet
        {
            public static class NetConversions
            {
                public static void WriteVector3(this BitWriter w, UnityEngine.Vector3 v) => w.WriteVector3(new NetVector3(v.x, v.y, v.z));
                public static void WriteVector2(this BitWriter w, UnityEngine.Vector2 v) => w.WriteVector2(new NetVector2(v.x, v.y));
                public static void WriteQuantizedVector3(this BitWriter w, UnityEngine.Vector3 v, float min, float max, float precision) => w.WriteQuantizedVector3(new NetVector3(v.x, v.y, v.z), min, max, precision);
                public static void WriteQuaternion(this BitWriter w, UnityEngine.Quaternion q, int bits = Quantization.DefaultQuaternionBits) => w.WriteQuaternion(new NetQuaternion(q.x, q.y, q.z, q.w), bits);
                public static UnityEngine.Vector3 ReadUnityVector3(this BitReader r) { var v = r.ReadVector3(); return new UnityEngine.Vector3(v.X, v.Y, v.Z); }
                public static UnityEngine.Vector2 ReadUnityVector2(this BitReader r) { var v = r.ReadVector2(); return new UnityEngine.Vector2(v.X, v.Y); }
                public static UnityEngine.Vector3 ReadQuantizedUnityVector3(this BitReader r, float min, float max, float precision) { var v = r.ReadQuantizedVector3(min, max, precision); return new UnityEngine.Vector3(v.X, v.Y, v.Z); }
                public static UnityEngine.Quaternion ReadUnityQuaternion(this BitReader r, int bits = Quantization.DefaultQuaternionBits) { var q = r.ReadQuaternion(bits); return new UnityEngine.Quaternion(q.X, q.Y, q.Z, q.W); }
            }

            /// <summary>NetworkBehaviour 스텁: 생성 코드가 쓰는 protected 멤버와 테스트용 public 진입점.</summary>
            public abstract class NetworkBehaviour
            {
                public readonly System.Collections.Generic.List<(uint RpcId, RpcMeta Meta, byte[] Args)> Sent = new System.Collections.Generic.List<(uint, RpcMeta, byte[])>();
                public bool LocalIsTarget = true;

                protected virtual void SerializeNetworked(BitWriter writer) { }
                protected virtual void DeserializeNetworked(BitReader reader) { }

                protected bool SendRpc(uint rpcId, RpcMeta meta, BitWriter args, out RpcInfo info)
                {
                    Sent.Add((rpcId, meta, args.ToArray()));
                    info = new RpcInfo(new PlayerRef(1), new Tick(5), true);
                    return LocalIsTarget && meta.InvokeLocal;
                }

                protected virtual bool TryGetRpcMeta(uint rpcId, out RpcMeta meta) { meta = default; return false; }
                protected virtual bool InvokeRpc(uint rpcId, BitReader reader, RpcInfo info) => false;

                public byte[] TestSerialize() { var w = new BitWriter(); SerializeNetworked(w); return w.ToArray(); }
                public void TestDeserialize(byte[] data) => DeserializeNetworked(new BitReader(data));
                public bool TestMeta(uint rpcId, out RpcMeta meta) => TryGetRpcMeta(rpcId, out meta);
                public bool TestInvoke(uint rpcId, byte[] args, RpcInfo info) => InvokeRpc(rpcId, new BitReader(args), info);
            }
        }
        """;

    public sealed class Result
    {
        public required Compilation Output { get; init; }
        public required ImmutableArray<Diagnostic> GeneratorDiagnostics { get; init; }
        public required ImmutableArray<SyntaxTree> GeneratedTrees { get; init; }

        public IEnumerable<Diagnostic> Errors =>
            Output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error);

        public string GeneratedText => string.Join("\n// ----\n", GeneratedTrees.Select(t => t.ToString()));

        public IEnumerable<string> Ids => GeneratorDiagnostics.Select(d => d.Id);

        /// <summary>컴파일해서 로드합니다. 오류가 있으면 생성 코드와 함께 실패합니다.</summary>
        public Assembly Load()
        {
            using var stream = new MemoryStream();
            var emit = Output.Emit(stream);
            if (!emit.Success)
                throw new InvalidOperationException("compilation failed:\n" +
                    string.Join("\n", emit.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)) + "\n\n" + GeneratedText);
            stream.Position = 0;
            return new AssemblyLoadContext("generated-" + Guid.NewGuid(), isCollectible: true).LoadFromStream(stream);
        }
    }

    public static Result Run(string source, bool includeStubs = true)
    {
        var parse = new CSharpParseOptions(LanguageVersion.CSharp9);
        var trees = new List<SyntaxTree> { CSharpSyntaxTree.ParseText(source, parse, "User.cs") };
        if (includeStubs) trees.Add(CSharpSyntaxTree.ParseText(Stubs, parse, "Stubs.cs"));
        var compilation = CSharpCompilation.Create("GeneratedTest", trees, References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Disable));

        GeneratorDriver driver = CSharpGeneratorDriver.Create(new[] { new NetworkBehaviourGenerator().AsSourceGenerator() }, parseOptions: parse);
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out var diagnostics);
        var run = driver.GetRunResult();
        return new Result
        {
            Output = output,
            GeneratorDiagnostics = diagnostics,
            GeneratedTrees = run.GeneratedTrees,
        };
    }

    private static readonly Lazy<List<MetadataReference>> LazyReferences = new(() =>
    {
        var paths = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator).ToList();
        paths.Add(typeof(BitWriter).Assembly.Location);
        paths.Add(typeof(RpcMeta).Assembly.Location);
        paths.Add(typeof(LiteNetLib.NetManager).Assembly.Location);
        return paths.Distinct().Select(p => (MetadataReference)MetadataReference.CreateFromFile(p)).ToList();
    });

    private static List<MetadataReference> References => LazyReferences.Value;

    // ---- 리플렉션 도우미 ----

    public static object New(this Assembly assembly, string typeName) =>
        Activator.CreateInstance(assembly.GetType(typeName, throwOnError: true)!)!;

    public static object? Get(this object target, string member)
    {
        var type = target.GetType();
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
        for (var t = type; t != null; t = t.BaseType)
        {
            if (t.GetProperty(member, flags | BindingFlags.DeclaredOnly) is { } p) return p.GetValue(target);
            if (t.GetField(member, flags | BindingFlags.DeclaredOnly) is { } f) return f.GetValue(target);
        }
        throw new MissingMemberException(type.Name, member);
    }

    public static void Set(this object target, string member, object? value)
    {
        var type = target.GetType();
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
        for (var t = type; t != null; t = t.BaseType)
        {
            if (t.GetProperty(member, flags | BindingFlags.DeclaredOnly) is { CanWrite: true } p)
            {
                p.SetValue(target, value);
                return;
            }
            if (t.GetField(member, flags | BindingFlags.DeclaredOnly) is { } f)
            {
                f.SetValue(target, value);
                return;
            }
        }
        throw new MissingMemberException(type.Name, member);
    }

    public static object? Call(this object target, string method, params object?[] args) =>
        target.GetType().GetMethod(method, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(target, args);

    /// <summary>스텁 UnityEngine 값 타입 인스턴스를 만듭니다.</summary>
    public static object Unity(this Assembly assembly, string typeName, params object[] args) =>
        Activator.CreateInstance(assembly.GetType("UnityEngine." + typeName, throwOnError: true)!, args)!;
}
