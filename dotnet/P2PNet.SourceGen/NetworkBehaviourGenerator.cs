using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace P2PNet.SourceGen;

/// <summary>
/// [Networked] 필드와 [Rpc] 메서드의 직렬화/디스패치 코드를 생성합니다.
///
/// - [Networked] 필드: SerializeNetworked/DeserializeNetworked override. `_score`/`m_score`/`score` 필드는 `Score` 프로퍼티도 만듭니다.
///   `[field: Networked] public int Score { get; set; }`처럼 자동 프로퍼티에 붙여도 됩니다.
/// - [Rpc] 메서드 Foo: 호출용 `RpcFoo(...)`, TryGetRpcMeta/InvokeRpc override.
/// 대상 타입은 P2PNet.NetworkBehaviour를 상속한 partial class여야 합니다.
/// </summary>
[Generator(LanguageNames.CSharp)]
public sealed class NetworkBehaviourGenerator : IIncrementalGenerator
{
    private const string NetworkedAttribute = "P2PNet.NetworkedAttribute";
    private const string RpcAttribute = "P2PNet.RpcAttribute";
    private const string NetworkBehaviour = "P2PNet.NetworkBehaviour";
    private const string RpcInfo = "P2PNet.RpcInfo";

    private static readonly SymbolDisplayFormat FullNameFormat = new(
        typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameAndContainingTypesAndNamespaces,
        genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters);

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var models = context.SyntaxProvider.CreateSyntaxProvider(
                static (node, _) => node is ClassDeclarationSyntax type && HasAttributedMember(type),
                static (ctx, ct) => Analyze(ctx, ct))
            .Where(static model => model != null)
            .Collect();
        context.RegisterSourceOutput(models, static (spc, all) => Emit(spc, all!));
    }

    private static bool HasAttributedMember(ClassDeclarationSyntax type)
    {
        foreach (var member in type.Members)
        {
            if (member is FieldDeclarationSyntax { AttributeLists.Count: > 0 } ||
                member is MethodDeclarationSyntax { AttributeLists.Count: > 0 } ||
                member is PropertyDeclarationSyntax { AttributeLists.Count: > 0 })
                return true;
        }
        return false;
    }

    // ---- 모델 ----

    internal sealed class TypeModel
    {
        public string Key = "";
        public string? Namespace;
        public readonly List<string> Containers = new();
        public string Declaration = "";
        public readonly List<FieldModel> Fields = new();
        public readonly List<RpcModel> Rpcs = new();
        public readonly List<Diagnostic> Diagnostics = new();
        public bool CanEmit = true;
    }

    internal sealed class FieldModel
    {
        public string Access = "";
        public string? PropertyName;
        public Codec Codec = null!;
    }

    internal sealed class RpcModel
    {
        public string Name = "";
        public uint RpcId;
        public int Sources;
        public int Targets;
        public int Channel;
        public bool InvokeLocal = true;
        public bool HasInfo;
        public readonly List<(string Name, Codec Codec)> Parameters = new();
    }

    // ---- 분석 ----

    private static TypeModel? Analyze(GeneratorSyntaxContext ctx, CancellationToken ct)
    {
        if (ctx.SemanticModel.GetDeclaredSymbol((ClassDeclarationSyntax)ctx.Node, ct) is not INamedTypeSymbol type) return null;

        var fields = new List<(IFieldSymbol Field, AttributeData Attribute)>();
        var methods = new List<(IMethodSymbol Method, AttributeData Attribute)>();
        foreach (var member in type.GetMembers())
        {
            if (member is IFieldSymbol field && FindAttribute(field, NetworkedAttribute) is { } networked) fields.Add((field, networked));
            else if (member is IMethodSymbol { MethodKind: MethodKind.Ordinary } method && FindAttribute(method, RpcAttribute) is { } rpc) methods.Add((method, rpc));
        }
        if (fields.Count == 0 && methods.Count == 0) return null;

        var model = new TypeModel { Key = type.ToDisplayString(FullNameFormat) };
        model.Namespace = type.ContainingNamespace is { IsGlobalNamespace: false } ns ? ns.ToDisplayString() : null;
        var typeLocation = type.Locations.FirstOrDefault();

        if (!DerivesFrom(type, NetworkBehaviour))
        {
            model.Diagnostics.Add(Diagnostic.Create(Diagnostics.NotNetworkBehaviour, typeLocation, type.Name));
            model.CanEmit = false;
            return model;
        }
        for (var t = type; t != null; t = t.ContainingType)
        {
            if (!IsPartial(t, ct))
            {
                model.Diagnostics.Add(Diagnostic.Create(Diagnostics.NotPartial, typeLocation, t.Name));
                model.CanEmit = false;
                return model;
            }
        }

        var containers = new List<string>();
        for (var t = type.ContainingType; t != null; t = t.ContainingType) containers.Insert(0, DeclarationOf(t));
        model.Containers.AddRange(containers);
        model.Declaration = DeclarationOf(type);

        var reserved = new HashSet<string>();
        foreach (var (method, _) in methods) reserved.Add("Rpc" + method.Name);

        foreach (var (field, attribute) in fields) AnalyzeField(model, type, field, attribute, reserved);
        foreach (var (method, attribute) in methods) AnalyzeRpc(model, type, method, attribute, methods);
        return model;
    }

    private static void AnalyzeField(TypeModel model, INamedTypeSymbol type, IFieldSymbol field, AttributeData attribute, HashSet<string> reserved)
    {
        var location = field.Locations.FirstOrDefault();
        string access;
        string? propertyName = null;
        string displayName = field.Name;

        if (field.AssociatedSymbol is IPropertySymbol property)
        {
            // [field: Networked] 자동 프로퍼티: 프로퍼티로 읽고 씁니다.
            displayName = property.Name;
            if (field.IsStatic || property.SetMethod == null)
            {
                model.Diagnostics.Add(Diagnostic.Create(Diagnostics.InvalidField, location, displayName));
                return;
            }
            access = "this." + Escape(property.Name);
        }
        else
        {
            if (field.IsStatic || field.IsConst || field.IsReadOnly || field.IsImplicitlyDeclared)
            {
                model.Diagnostics.Add(Diagnostic.Create(Diagnostics.InvalidField, location, field.Name));
                return;
            }
            access = "this." + Escape(field.Name);
            propertyName = PropertyNameFor(field.Name);
            // 타입 이름과 같은 멤버는 C#에서 허용되지 않으므로(CS0542) 이름 충돌로 봅니다.
            if (propertyName != null && (propertyName == type.Name || HasMember(type, propertyName) || reserved.Contains(propertyName)))
            {
                model.Diagnostics.Add(Diagnostic.Create(Diagnostics.PropertyConflict, location, field.Name, propertyName));
                propertyName = null;
            }
        }

        var codec = Codec.For(field.Type, NetworkedOptions.From(attribute), out string? optionError, out string? unsupported);
        if (codec == null)
        {
            model.Diagnostics.Add(optionError != null
                ? Diagnostic.Create(Diagnostics.InvalidOptions, location, displayName, optionError)
                : Diagnostic.Create(Diagnostics.UnsupportedType, location, displayName, field.Type.ToDisplayString(), unsupported ?? ""));
            return;
        }
        if (propertyName != null) reserved.Add(propertyName);
        model.Fields.Add(new FieldModel { Access = access, PropertyName = propertyName, Codec = codec });
    }

    private static void AnalyzeRpc(TypeModel model, INamedTypeSymbol type, IMethodSymbol method, AttributeData attribute,
        List<(IMethodSymbol Method, AttributeData Attribute)> all)
    {
        var location = method.Locations.FirstOrDefault();
        string Fail(string reason)
        {
            model.Diagnostics.Add(Diagnostic.Create(Diagnostics.InvalidRpc, location, method.Name, reason));
            return reason;
        }

        if (method.IsStatic) { Fail("RPC methods must not be static"); return; }
        if (!method.ReturnsVoid) { Fail("RPC methods must return void"); return; }
        if (method.IsGenericMethod) { Fail("RPC methods must not be generic"); return; }
        if (method.Name.StartsWith("Rpc", System.StringComparison.Ordinal))
        {
            model.Diagnostics.Add(Diagnostic.Create(Diagnostics.RpcName, location, method.Name,
                $"the handler name must not start with 'Rpc'; name it '{method.Name.Substring(3)}' and call the generated 'Rpc{method.Name.Substring(3)}'"));
            return;
        }
        if (all.Count(m => m.Method.Name == method.Name) > 1)
        {
            model.Diagnostics.Add(Diagnostic.Create(Diagnostics.RpcName, location, method.Name, "overloaded RPCs are not supported"));
            return;
        }
        if (HasMember(type, "Rpc" + method.Name))
        {
            model.Diagnostics.Add(Diagnostic.Create(Diagnostics.RpcName, location, method.Name, $"a member named 'Rpc{method.Name}' already exists"));
            return;
        }

        var rpc = new RpcModel
        {
            Name = method.Name,
            RpcId = RpcIdOf(type.ToDisplayString(FullNameFormat), method.Name),
            Sources = 7,
            Targets = 7,
        };
        if (attribute.ConstructorArguments.Length == 2)
        {
            rpc.Sources = System.Convert.ToInt32(attribute.ConstructorArguments[0].Value);
            rpc.Targets = System.Convert.ToInt32(attribute.ConstructorArguments[1].Value);
        }
        foreach (var pair in attribute.NamedArguments)
        {
            if (pair.Key == "Channel") rpc.Channel = System.Convert.ToInt32(pair.Value.Value);
            else if (pair.Key == "InvokeLocal") rpc.InvokeLocal = pair.Value.Value is true;
        }
        if (rpc.Sources == 0 || rpc.Targets == 0) { Fail("Sources and Targets must not be empty"); return; }

        var parameters = method.Parameters;
        for (int i = 0; i < parameters.Length; i++)
        {
            var parameter = parameters[i];
            if (parameter.RefKind != RefKind.None) { Fail($"parameter '{parameter.Name}' must not be ref, out or in"); return; }
            if (parameter.IsParams) { Fail($"parameter '{parameter.Name}' must not be params"); return; }
            if (parameter.Type.ToDisplayString() == RpcInfo)
            {
                if (i != parameters.Length - 1) { Fail("an RpcInfo parameter must be the last parameter"); return; }
                rpc.HasInfo = true;
                continue;
            }
            var codec = Codec.For(parameter.Type, default, out _, out string? unsupported);
            if (codec == null)
            {
                model.Diagnostics.Add(Diagnostic.Create(Diagnostics.UnsupportedType, parameter.Locations.FirstOrDefault() ?? location,
                    $"{method.Name}({parameter.Name})", parameter.Type.ToDisplayString(), unsupported ?? ""));
                return;
            }
            rpc.Parameters.Add((Escape(parameter.Name), codec));
        }
        model.Rpcs.Add(rpc);
    }

    private static AttributeData? FindAttribute(ISymbol symbol, string attributeName)
    {
        foreach (var attribute in symbol.GetAttributes())
            if (attribute.AttributeClass?.ToDisplayString() == attributeName) return attribute;
        return null;
    }

    private static bool DerivesFrom(INamedTypeSymbol type, string baseName)
    {
        for (var t = type.BaseType; t != null; t = t.BaseType)
            if (t.ToDisplayString() == baseName) return true;
        return false;
    }

    private static bool IsPartial(INamedTypeSymbol type, CancellationToken ct)
    {
        foreach (var reference in type.DeclaringSyntaxReferences)
            if (reference.GetSyntax(ct) is TypeDeclarationSyntax declaration && !declaration.Modifiers.Any(SyntaxKind.PartialKeyword))
                return false;
        return type.DeclaringSyntaxReferences.Length > 0;
    }

    private static bool HasMember(INamedTypeSymbol type, string name)
    {
        for (var t = type; t != null; t = t.BaseType)
            if (t.GetMembers(name).Length > 0) return true;
        return false;
    }

    private static string DeclarationOf(INamedTypeSymbol type)
    {
        string keyword = type.IsRecord
            ? (type.IsValueType ? "record struct" : "record")
            : type.TypeKind == TypeKind.Struct ? "struct" : type.TypeKind == TypeKind.Interface ? "interface" : "class";
        string parameters = type.TypeParameters.Length == 0 ? "" : "<" + string.Join(", ", type.TypeParameters.Select(p => p.Name)) + ">";
        return $"partial {keyword} {Escape(type.Name)}{parameters}";
    }

    /// <summary>_score / m_score / score → Score. 이미 대문자로 시작하는 이름이면 null(프로퍼티 없음).</summary>
    internal static string? PropertyNameFor(string field)
    {
        string name = field.StartsWith("m_", System.StringComparison.Ordinal) ? field.Substring(2) : field.TrimStart('_');
        if (name.Length == 0 || !char.IsLetter(name[0])) return null;
        name = char.ToUpperInvariant(name[0]) + name.Substring(1);
        return name == field ? null : name;
    }

    /// <summary>P2PNet.RpcIds.Compute와 같은 규칙: FNV-1a 32("Type.Method").</summary>
    internal static uint RpcIdOf(string declaringType, string method)
    {
        uint hash = 2166136261;
        foreach (char c in declaringType + "." + method)
        {
            hash ^= c;
            hash *= 16777619;
        }
        return hash;
    }

    private static string Escape(string identifier) =>
        SyntaxFacts.GetKeywordKind(identifier) != SyntaxKind.None ? "@" + identifier : identifier;

    // ---- 출력 ----

    private static void Emit(SourceProductionContext context, ImmutableArray<TypeModel> models)
    {
        var seen = new HashSet<string>();
        foreach (var model in models)
        {
            // partial 선언마다 같은 모델이 나오므로 타입당 한 번만 처리합니다.
            if (!seen.Add(model.Key)) continue;
            foreach (var diagnostic in model.Diagnostics) context.ReportDiagnostic(diagnostic);
            if (!model.CanEmit || (model.Fields.Count == 0 && model.Rpcs.Count == 0)) continue;
            context.AddSource(HintName(model.Key), SourceText.From(Generate(model), Encoding.UTF8));
        }
    }

    private static string HintName(string key)
    {
        var builder = new StringBuilder();
        foreach (char c in key) builder.Append(char.IsLetterOrDigit(c) || c == '.' ? c : '_');
        return builder.Append(".P2PNet.g.cs").ToString();
    }

    internal static string Generate(TypeModel model)
    {
        var w = new CodeWriter();
        w.Line("// <auto-generated/> P2PNet.SourceGen");
        w.Line("#pragma warning disable");
        w.Line("#nullable disable");
        if (model.Namespace != null) w.Open("namespace " + model.Namespace);
        foreach (var container in model.Containers) w.Open(container);
        w.Open(model.Declaration);

        if (model.Fields.Count > 0) EmitFields(w, model);
        if (model.Rpcs.Count > 0) EmitRpcs(w, model);

        w.Close();
        foreach (var _ in model.Containers) w.Close();
        if (model.Namespace != null) w.Close();
        return w.ToString();
    }

    private static void EmitFields(CodeWriter w, TypeModel model)
    {
        foreach (var field in model.Fields)
        {
            if (field.PropertyName == null) continue;
            w.Line($"/// <summary>[Networked] {field.Access.Substring(5)}</summary>");
            w.Open($"public {field.Codec.TypeName} {field.PropertyName}");
            w.Line($"get => {field.Access};");
            w.Line($"set => {field.Access} = value;");
            w.Close();
            w.Line();
        }

        w.Open("protected override void SerializeNetworked(global::P2PNet.BitWriter writer)");
        w.Line("base.SerializeNetworked(writer);");
        foreach (var field in model.Fields) w.Line(field.Codec.Write("writer", field.Access));
        w.Close();
        w.Line();
        w.Open("protected override void DeserializeNetworked(global::P2PNet.BitReader reader)");
        w.Line("base.DeserializeNetworked(reader);");
        foreach (var field in model.Fields) w.Line(field.Codec.Read("reader", field.Access));
        w.Close();
        w.Line();
    }

    private static void EmitRpcs(CodeWriter w, TypeModel model)
    {
        foreach (var rpc in model.Rpcs)
        {
            string parameters = string.Join(", ", rpc.Parameters.Select(p => $"{p.Codec.TypeName} {p.Name}"));
            string arguments = string.Join(", ", rpc.Parameters.Select(p => p.Name).Concat(rpc.HasInfo ? new[] { "__info" } : new string[0]));
            w.Line($"/// <summary>RPC {rpc.Name} 호출 (호스트를 거쳐 대상에게 전달, 이 피어가 대상이면 바로 실행).</summary>");
            w.Open($"public void Rpc{rpc.Name}({parameters})");
            w.Line($"var __meta = {MetaExpression(rpc)};");
            w.Line("var __writer = global::P2PNet.BitWriter.Rent();");
            w.Open("try");
            foreach (var (name, codec) in rpc.Parameters) w.Line(codec.Write("__writer", name));
            w.Line($"if (this.SendRpc({Hex(rpc.RpcId)}, __meta, __writer, out var __info)) this.{Escape(rpc.Name)}({arguments});");
            w.Close();
            w.Open("finally");
            w.Line("global::P2PNet.BitWriter.Return(__writer);");
            w.Close();
            w.Close();
            w.Line();
        }

        w.Open("protected override bool TryGetRpcMeta(uint rpcId, out global::P2PNet.RpcMeta meta)");
        w.Open("switch (rpcId)");
        foreach (var rpc in model.Rpcs) w.Line($"case {Hex(rpc.RpcId)}: meta = {MetaExpression(rpc)}; return true;");
        w.Close();
        w.Line("return base.TryGetRpcMeta(rpcId, out meta);");
        w.Close();
        w.Line();

        w.Open("protected override bool InvokeRpc(uint rpcId, global::P2PNet.BitReader reader, global::P2PNet.RpcInfo info)");
        w.Open("switch (rpcId)");
        foreach (var rpc in model.Rpcs)
        {
            w.Line($"case {Hex(rpc.RpcId)}:");
            w.Open("");
            var locals = new List<string>();
            for (int i = 0; i < rpc.Parameters.Count; i++)
            {
                var codec = rpc.Parameters[i].Codec;
                string local = "__a" + i;
                locals.Add(local);
                w.Line($"{codec.TypeName} {local} = default({codec.TypeName});");
                w.Line(codec.Read("reader", local));
            }
            if (rpc.HasInfo) locals.Add("info");
            w.Line($"this.{Escape(rpc.Name)}({string.Join(", ", locals)});");
            w.Line("return true;");
            w.Close();
        }
        w.Close();
        w.Line("return base.InvokeRpc(rpcId, reader, info);");
        w.Close();
    }

    private static string MetaExpression(RpcModel rpc) =>
        $"new global::P2PNet.RpcMeta((global::P2PNet.RpcSources){rpc.Sources}, (global::P2PNet.RpcTargets){rpc.Targets}, " +
        $"(global::P2PNet.RpcChannel){rpc.Channel}, {(rpc.InvokeLocal ? "true" : "false")})";

    private static string Hex(uint value) => "0x" + value.ToString("X8") + "u";

    /// <summary>들여쓰기를 관리하는 간단한 코드 작성기.</summary>
    private sealed class CodeWriter
    {
        private readonly StringBuilder _builder = new();
        private int _indent;

        public void Line(string text = "")
        {
            if (text.Length > 0) _builder.Append(' ', _indent * 4).Append(text);
            _builder.Append('\n');
        }

        /// <summary>header 줄(비어 있으면 생략)과 여는 중괄호.</summary>
        public void Open(string header)
        {
            if (header.Length > 0) Line(header);
            Line("{");
            _indent++;
        }

        public void Close()
        {
            _indent--;
            Line("}");
        }

        public override string ToString() => _builder.ToString();
    }
}
