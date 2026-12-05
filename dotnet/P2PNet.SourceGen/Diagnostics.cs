using Microsoft.CodeAnalysis;

namespace P2PNet.SourceGen;

/// <summary>생성기가 내는 진단. 문서: docs/architecture.md 7장 "Source Generator".</summary>
internal static class Diagnostics
{
    private const string Category = "P2PNet";

    public static readonly DiagnosticDescriptor NotPartial = new(
        "P2PN001", "Network behaviour must be partial",
        "'{0}' must be declared partial (and so must its containing types) to use [Networked] or [Rpc]",
        Category, DiagnosticSeverity.Error, isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor NotNetworkBehaviour = new(
        "P2PN002", "[Networked]/[Rpc] outside a NetworkBehaviour",
        "'{0}' uses [Networked] or [Rpc] but does not derive from P2PNet.NetworkBehaviour",
        Category, DiagnosticSeverity.Error, isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor UnsupportedType = new(
        "P2PN003", "Unsupported network type",
        "'{0}' has type '{1}', which cannot be sent over the network{2}",
        Category, DiagnosticSeverity.Error, isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor InvalidOptions = new(
        "P2PN004", "Invalid [Networked] options",
        "[Networked] options on '{0}' are invalid: {1}",
        Category, DiagnosticSeverity.Error, isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor InvalidField = new(
        "P2PN005", "Invalid [Networked] field",
        "[Networked] '{0}' must be an instance field (not static, readonly or const) or an auto-property backing field with a setter",
        Category, DiagnosticSeverity.Error, isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor InvalidRpc = new(
        "P2PN006", "Invalid RPC method",
        "RPC '{0}' is invalid: {1}",
        Category, DiagnosticSeverity.Error, isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor RpcName = new(
        "P2PN007", "Invalid RPC name",
        "RPC '{0}': {1}",
        Category, DiagnosticSeverity.Error, isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor PropertyConflict = new(
        "P2PN008", "Networked property not generated",
        "The name '{1}' is already used (by a member or by the type itself), so no property is generated for [Networked] field '{0}'",
        Category, DiagnosticSeverity.Warning, isEnabledByDefault: true);
}
