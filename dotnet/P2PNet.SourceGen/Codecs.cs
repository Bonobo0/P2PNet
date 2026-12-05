using System;
using System.Globalization;
using System.Linq;
using Microsoft.CodeAnalysis;

namespace P2PNet.SourceGen;

/// <summary>[Networked] 옵션 (속성의 named argument).</summary>
internal readonly struct NetworkedOptions
{
    public readonly float Min;
    public readonly float Max;
    public readonly float Precision;
    public readonly int MaxLength;

    public NetworkedOptions(float min, float max, float precision, int maxLength)
    {
        Min = min;
        Max = max;
        Precision = precision;
        MaxLength = maxLength;
    }

    public bool Quantized => Precision > 0;
    public bool HasRange => Min != 0 || Max != 0;

    public static NetworkedOptions From(AttributeData? attribute)
    {
        float min = 0, max = 0, precision = 0;
        int maxLength = 0;
        if (attribute != null)
        {
            foreach (var pair in attribute.NamedArguments)
            {
                var value = pair.Value.Value;
                switch (pair.Key)
                {
                    case "Min": min = Convert.ToSingle(value, CultureInfo.InvariantCulture); break;
                    case "Max": max = Convert.ToSingle(value, CultureInfo.InvariantCulture); break;
                    case "Precision": precision = Convert.ToSingle(value, CultureInfo.InvariantCulture); break;
                    case "MaxLength": maxLength = Convert.ToInt32(value, CultureInfo.InvariantCulture); break;
                }
            }
        }
        return new NetworkedOptions(min, max, precision, maxLength);
    }
}

/// <summary>
/// 타입 하나를 BitWriter/BitReader로 쓰고 읽는 코드 조각.
/// Write(writer, value)는 문장, Read(reader, target)는 target에 값을 넣는 문장을 돌려줍니다.
/// </summary>
internal sealed class Codec
{
    private readonly Func<string, string, string> _write;
    private readonly Func<string, string, string> _read;

    public Codec(string typeName, Func<string, string, string> write, Func<string, string, string> read)
    {
        TypeName = typeName;
        _write = write;
        _read = read;
    }

    /// <summary>생성 코드에 쓰는 전체 이름 (global:: 포함).</summary>
    public string TypeName { get; }

    public string Write(string writer, string value) => _write(writer, value);
    public string Read(string reader, string target) => _read(reader, target);

    private const string Conv = "global::P2PNet.NetConversions";

    /// <summary>
    /// 지원하는 타입이면 codec을 돌려줍니다. 옵션이 타입과 맞지 않으면 null과 함께 optionError를,
    /// 지원하지 않는 타입이면 null과 함께 unsupportedReason(없으면 빈 문자열)을 채웁니다.
    /// </summary>
    public static Codec? For(ITypeSymbol type, NetworkedOptions options, out string? optionError, out string? unsupportedReason)
    {
        optionError = null;
        unsupportedReason = null;
        string t = type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        string name = type.ToDisplayString();
        bool quantizable = type.SpecialType == SpecialType.System_Single || name is "UnityEngine.Vector3" or "P2PNet.NetVector3";

        if (options.Quantized || options.HasRange)
        {
            if (!quantizable) optionError = "Min/Max/Precision only apply to float, Vector3 and NetVector3";
            else if (!options.Quantized) optionError = "Min/Max require Precision > 0";
            else if (!(options.Max > options.Min)) optionError = "Max must be greater than Min";
            else if ((options.Max - (double)options.Min) / options.Precision > 4294967296.0) optionError = "(Max - Min) / Precision needs more than 32 bits";
            if (optionError != null) return null;
        }
        if (options.MaxLength != 0 && type.SpecialType != SpecialType.System_String)
        {
            optionError = "MaxLength only applies to string";
            return null;
        }
        if (options.MaxLength < 0)
        {
            optionError = "MaxLength must be positive";
            return null;
        }

        string q = options.Quantized ? $"{F(options.Min)}, {F(options.Max)}, {F(options.Precision)}" : "";

        switch (type.SpecialType)
        {
            case SpecialType.System_Boolean:
                return new Codec(t, (w, v) => $"{w}.WriteBool({v});", (r, x) => $"{x} = {r}.ReadBool();");
            case SpecialType.System_Byte:
                return new Codec(t, (w, v) => $"{w}.WriteByte({v});", (r, x) => $"{x} = {r}.ReadByte();");
            case SpecialType.System_SByte:
                return new Codec(t, (w, v) => $"{w}.WriteByte(unchecked((byte){v}));", (r, x) => $"{x} = unchecked((sbyte){r}.ReadByte());");
            case SpecialType.System_Int16:
                return new Codec(t, (w, v) => $"{w}.WriteVarInt({v});", (r, x) => $"{x} = unchecked((short){r}.ReadVarInt());");
            case SpecialType.System_UInt16:
                return new Codec(t, (w, v) => $"{w}.WriteVarUInt({v});", (r, x) => $"{x} = unchecked((ushort){r}.ReadVarUInt());");
            case SpecialType.System_Char:
                return new Codec(t, (w, v) => $"{w}.WriteVarUInt({v});", (r, x) => $"{x} = unchecked((char){r}.ReadVarUInt());");
            case SpecialType.System_Int32:
                return new Codec(t, (w, v) => $"{w}.WriteVarInt({v});", (r, x) => $"{x} = unchecked((int){r}.ReadVarInt());");
            case SpecialType.System_UInt32:
                return new Codec(t, (w, v) => $"{w}.WriteVarUInt({v});", (r, x) => $"{x} = unchecked((uint){r}.ReadVarUInt());");
            case SpecialType.System_Int64:
                return new Codec(t, (w, v) => $"{w}.WriteVarInt({v});", (r, x) => $"{x} = {r}.ReadVarInt();");
            case SpecialType.System_UInt64:
                return new Codec(t, (w, v) => $"{w}.WriteVarUInt({v});", (r, x) => $"{x} = {r}.ReadVarUInt();");
            case SpecialType.System_Single:
                return options.Quantized
                    ? new Codec(t, (w, v) => $"{w}.WriteQuantizedFloat({v}, {q});", (r, x) => $"{x} = {r}.ReadQuantizedFloat({q});")
                    : new Codec(t, (w, v) => $"{w}.WriteFloat({v});", (r, x) => $"{x} = {r}.ReadFloat();");
            case SpecialType.System_Double:
                return new Codec(t, (w, v) => $"{w}.WriteDouble({v});", (r, x) => $"{x} = {r}.ReadDouble();");
            case SpecialType.System_String:
            {
                int max = options.MaxLength > 0 ? options.MaxLength : 256;
                return new Codec(t, (w, v) => $"{w}.WriteString({v}, {max});", (r, x) => $"{x} = {r}.ReadString({max});");
            }
        }

        if (type.TypeKind == TypeKind.Enum && type is INamedTypeSymbol { EnumUnderlyingType: { } underlying })
        {
            bool signed = underlying.SpecialType is SpecialType.System_SByte or SpecialType.System_Int16 or SpecialType.System_Int32 or SpecialType.System_Int64;
            return signed
                ? new Codec(t, (w, v) => $"{w}.WriteVarInt((long){v});", (r, x) => $"{x} = unchecked(({t}){r}.ReadVarInt());")
                : new Codec(t, (w, v) => $"{w}.WriteVarUInt((ulong){v});", (r, x) => $"{x} = unchecked(({t}){r}.ReadVarUInt());");
        }

        switch (name)
        {
            case "P2PNet.Tick":
                return new Codec(t, (w, v) => $"{w}.WriteVarUInt((ulong){v}.Raw);", (r, x) => $"{x} = new global::P2PNet.Tick({r}.ReadVarUIntBounded(int.MaxValue));");
            case "P2PNet.NetworkId":
                return new Codec(t, (w, v) => $"{w}.WriteVarUInt({v}.Raw);", (r, x) => $"{x} = new global::P2PNet.NetworkId({r}.ReadVarUInt32());");
            case "P2PNet.PlayerRef":
                return new Codec(t, (w, v) => $"{w}.WritePlayerRef({v});", (r, x) => $"{x} = {r}.ReadPlayerRef();");
            case "P2PNet.NetVector3":
                return options.Quantized
                    ? new Codec(t, (w, v) => $"{w}.WriteQuantizedVector3({v}, {q});", (r, x) => $"{x} = {r}.ReadQuantizedVector3({q});")
                    : new Codec(t, (w, v) => $"{w}.WriteVector3({v});", (r, x) => $"{x} = {r}.ReadVector3();");
            case "P2PNet.NetVector2":
                return new Codec(t, (w, v) => $"{w}.WriteVector2({v});", (r, x) => $"{x} = {r}.ReadVector2();");
            case "P2PNet.NetQuaternion":
                return new Codec(t, (w, v) => $"{w}.WriteQuaternion({v});", (r, x) => $"{x} = {r}.ReadQuaternion();");
            case "UnityEngine.Vector3":
                return options.Quantized
                    ? new Codec(t, (w, v) => $"{Conv}.WriteQuantizedVector3({w}, {v}, {q});", (r, x) => $"{x} = {Conv}.ReadQuantizedUnityVector3({r}, {q});")
                    : new Codec(t, (w, v) => $"{Conv}.WriteVector3({w}, {v});", (r, x) => $"{x} = {Conv}.ReadUnityVector3({r});");
            case "UnityEngine.Vector2":
                return new Codec(t, (w, v) => $"{Conv}.WriteVector2({w}, {v});", (r, x) => $"{x} = {Conv}.ReadUnityVector2({r});");
            case "UnityEngine.Quaternion":
                return new Codec(t, (w, v) => $"{Conv}.WriteQuaternion({w}, {v});", (r, x) => $"{x} = {Conv}.ReadUnityQuaternion({r});");
            case "UnityEngine.Color":
                return new Codec(t,
                    (w, v) => $"{w}.WriteFloat({v}.r); {w}.WriteFloat({v}.g); {w}.WriteFloat({v}.b); {w}.WriteFloat({v}.a);",
                    (r, x) => $"{x} = new {t}({r}.ReadFloat(), {r}.ReadFloat(), {r}.ReadFloat(), {r}.ReadFloat());");
            case "UnityEngine.Color32":
                return new Codec(t,
                    (w, v) => $"{w}.WriteByte({v}.r); {w}.WriteByte({v}.g); {w}.WriteByte({v}.b); {w}.WriteByte({v}.a);",
                    (r, x) => $"{x} = new {t}({r}.ReadByte(), {r}.ReadByte(), {r}.ReadByte(), {r}.ReadByte());");
            case "UnityEngine.Vector2Int":
                return new Codec(t,
                    (w, v) => $"{w}.WriteVarInt({v}.x); {w}.WriteVarInt({v}.y);",
                    (r, x) => $"{x} = new {t}(unchecked((int){r}.ReadVarInt()), unchecked((int){r}.ReadVarInt()));");
            case "UnityEngine.Vector3Int":
                return new Codec(t,
                    (w, v) => $"{w}.WriteVarInt({v}.x); {w}.WriteVarInt({v}.y); {w}.WriteVarInt({v}.z);",
                    (r, x) => $"{x} = new {t}(unchecked((int){r}.ReadVarInt()), unchecked((int){r}.ReadVarInt()), unchecked((int){r}.ReadVarInt()));");
        }

        if (type.AllInterfaces.Any(i => i.ToDisplayString() == "P2PNet.INetworkStruct"))
        {
            if (!type.IsValueType)
            {
                unsupportedReason = " (INetworkStruct types must be structs)";
                return null;
            }
            return new Codec(t,
                (w, v) => $"{v}.Write({w});",
                (r, x) => $"{{ var __s = default({t}); __s.Read({r}); {x} = __s; }}");
        }

        unsupportedReason = type.TypeKind == TypeKind.Array
            ? " (arrays are not supported; use an INetworkStruct)"
            : " (supported: primitives, string, enums, Tick, NetworkId, PlayerRef, Net/Unity vectors and quaternions, Color, INetworkStruct structs)";
        return null;
    }

    /// <summary>C# float 리터럴 (invariant, 음수는 괄호).</summary>
    public static string F(float value)
    {
        string text = value.ToString("R", CultureInfo.InvariantCulture) + "f";
        return value < 0 ? "(" + text + ")" : text;
    }
}
