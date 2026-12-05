namespace P2PNet.SourceGen.Tests;

/// <summary>잘못된 선언마다 정해진 진단(P2PN001~008)이 나오는지 확인합니다.</summary>
public class DiagnosticTests
{
    private static GeneratorHarness.Result Run(string body, string header = "public partial class Bad : NetworkBehaviour") =>
        GeneratorHarness.Run($$"""
            using P2PNet;
            using UnityEngine;
            namespace Game
            {
                {{header}}
                {
                    {{body}}
                }
            }
            """);

    private static void AssertDiagnostic(GeneratorHarness.Result result, string id, string? messagePart = null)
    {
        var diagnostic = result.GeneratorDiagnostics.FirstOrDefault(d => d.Id == id);
        Assert.True(diagnostic != null, $"expected {id}, got [{string.Join(", ", result.GeneratorDiagnostics.Select(d => d.Id + ": " + d.GetMessage()))}]");
        if (messagePart != null) Assert.Contains(messagePart, diagnostic!.GetMessage());
        Assert.NotEqual(Microsoft.CodeAnalysis.Location.None, diagnostic!.Location);
    }

    [Fact]
    public void NotPartial_P2PN001()
    {
        AssertDiagnostic(Run("[Networked] int _x;", "public class Bad : NetworkBehaviour"), "P2PN001", "'Bad'");
        // 바깥 타입도 partial이어야 합니다.
        var nested = GeneratorHarness.Run("""
            using P2PNet;
            public class Outer { public partial class Inner : NetworkBehaviour { [Networked] int _x; } }
            """);
        AssertDiagnostic(nested, "P2PN001", "'Outer'");
        Assert.Empty(nested.GeneratedTrees);
    }

    [Fact]
    public void NotNetworkBehaviour_P2PN002()
    {
        var result = Run("[Networked] int _x; [Rpc] void Hit() { }", "public partial class Bad");
        AssertDiagnostic(result, "P2PN002");
        Assert.Empty(result.GeneratedTrees);
    }

    [Fact]
    public void UnsupportedTypes_P2PN003()
    {
        AssertDiagnostic(Run("[Networked] int[] _values;"), "P2PN003", "arrays");
        AssertDiagnostic(Run("[Networked] System.Collections.Generic.List<int> _values;"), "P2PN003");
        AssertDiagnostic(Run("[Networked] int? _maybe;"), "P2PN003");
        AssertDiagnostic(Run("[Rpc] void Send(object payload) { }"), "P2PN003", "Send(payload)");
        AssertDiagnostic(GeneratorHarness.Run("""
            using P2PNet;
            public class Data : INetworkStruct { public void Write(BitWriter w) { } public void Read(BitReader r) { } }
            public partial class Bad : NetworkBehaviour { [Networked] Data _data; }
            """), "P2PN003", "must be structs");
    }

    [Fact]
    public void InvalidOptions_P2PN004()
    {
        AssertDiagnostic(Run("[Networked(Precision = 0.1f, Min = 0, Max = 1)] int _x;"), "P2PN004", "only apply to float");
        AssertDiagnostic(Run("[Networked(Min = 0, Max = 10)] float _x;"), "P2PN004", "require Precision");
        AssertDiagnostic(Run("[Networked(Min = 5, Max = 5, Precision = 0.1f)] float _x;"), "P2PN004", "Max must be greater");
        AssertDiagnostic(Run("[Networked(Min = -1e9f, Max = 1e9f, Precision = 1e-6f)] float _x;"), "P2PN004", "32 bits");
        AssertDiagnostic(Run("[Networked(MaxLength = 10)] int _x;"), "P2PN004", "MaxLength");
    }

    [Fact]
    public void InvalidFields_P2PN005()
    {
        AssertDiagnostic(Run("[Networked] static int _x;"), "P2PN005");
        AssertDiagnostic(Run("[Networked] readonly int _x;"), "P2PN005");
        AssertDiagnostic(Run("[field: Networked] public int Score { get; }"), "P2PN005");
    }

    [Fact]
    public void InvalidRpcs_P2PN006()
    {
        AssertDiagnostic(Run("[Rpc] static void Hit() { }"), "P2PN006", "static");
        AssertDiagnostic(Run("[Rpc] int Hit() => 0;"), "P2PN006", "return void");
        AssertDiagnostic(Run("[Rpc] void Hit<T>() { }"), "P2PN006", "generic");
        AssertDiagnostic(Run("[Rpc] void Hit(ref int x) { }"), "P2PN006", "ref, out or in");
        AssertDiagnostic(Run("[Rpc] void Hit(RpcInfo info, int x) { }"), "P2PN006", "last parameter");
        AssertDiagnostic(Run("[Rpc] void Hit(params int[] x) { }"), "P2PN006", "params");
    }

    [Fact]
    public void RpcNames_P2PN007()
    {
        AssertDiagnostic(Run("[Rpc] void RpcHit() { }"), "P2PN007", "must not start with 'Rpc'");
        AssertDiagnostic(Run("[Rpc] void Hit() { } [Rpc] void Hit(int x) { }"), "P2PN007", "overloaded");
        AssertDiagnostic(Run("[Rpc] void Hit() { } public void RpcHit() { }"), "P2PN007", "already exists");
    }

    [Fact]
    public void PropertyConflict_P2PN008_IsAWarning_AndStillSerializes()
    {
        var result = Run("[Networked] int _score; public int Score => 0;");
        AssertDiagnostic(result, "P2PN008", "'Score'");
        Assert.Equal(Microsoft.CodeAnalysis.DiagnosticSeverity.Warning, result.GeneratorDiagnostics.Single().Severity);
        Assert.Empty(result.Errors);
        Assert.Contains("this._score", result.GeneratedText);
    }

    /// <summary>회귀: 프로퍼티 이름이 타입 이름과 같으면(CS0542) 프로퍼티를 만들지 않고 P2PN008 경고만 냅니다.</summary>
    [Fact]
    public void PropertyNamedLikeItsType_P2PN008_DoesNotBreakCompilation()
    {
        var result = Run("[Networked] float _stamina;", "public partial class Stamina : NetworkBehaviour");
        AssertDiagnostic(result, "P2PN008", "'Stamina'");
        Assert.Empty(result.Errors);
        Assert.Contains("this._stamina", result.GeneratedText);
        Assert.DoesNotContain("public float Stamina", result.GeneratedText);
    }

    [Fact]
    public void ValidMembers_AreStillGenerated_WhenOneMemberIsInvalid()
    {
        var result = Run("[Networked] int[] _bad; [Networked] int _good;");
        AssertDiagnostic(result, "P2PN003");
        Assert.Contains("this._good", result.GeneratedText);
        Assert.DoesNotContain("_bad", result.GeneratedText);
    }
}
