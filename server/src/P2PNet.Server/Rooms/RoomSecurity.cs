using System.Security.Cryptography;
using System.Text;

namespace P2PNet.Server.Rooms;

/// <summary>룸 코드 생성기. 테스트에서 충돌을 재현할 수 있게 인터페이스로 둡니다.</summary>
public interface IRoomCodeGenerator
{
    string Next();
}

/// <summary>헷갈리는 문자(0/O, 1/I)를 뺀 32자 알파벳으로 6자리 코드를 만듭니다. 약 10억 가지입니다.</summary>
public sealed class RandomRoomCodeGenerator : IRoomCodeGenerator
{
    public const string Alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
    public const int Length = 6;

    public string Next() => RandomNumberGenerator.GetString(Alphabet, Length);

    /// <summary>사용자 입력 코드를 정규화합니다. 대문자로 바꾸고 공백과 '-'를 없앱니다. 형식이 틀리면 null.</summary>
    public static string? Normalize(string? code)
    {
        if (string.IsNullOrWhiteSpace(code)) return null;
        var builder = new StringBuilder(Length);
        foreach (char c in code)
        {
            if (c == ' ' || c == '-') continue;
            char upper = char.ToUpperInvariant(c);
            if (Alphabet.IndexOf(upper) < 0) return null;
            builder.Append(upper);
            if (builder.Length > Length) return null;
        }
        return builder.Length == Length ? builder.ToString() : null;
    }
}

/// <summary>랜덤 식별자와 비밀번호 해시.</summary>
public static class RoomSecurity
{
    public static string NewToken(int bytes = 32) => Base64Url(RandomNumberGenerator.GetBytes(bytes));

    public static string NewRoomId() => "r_" + Base64Url(RandomNumberGenerator.GetBytes(12));

    public static string Base64Url(ReadOnlySpan<byte> data) =>
        Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static PasswordHash HashPassword(string password, int iterations)
    {
        byte[] salt = RandomNumberGenerator.GetBytes(16);
        byte[] hash = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, iterations, HashAlgorithmName.SHA256, 32);
        return new PasswordHash(salt, hash, iterations);
    }

    public static bool Verify(PasswordHash stored, string? password)
    {
        if (password is null || password.Length > RoomOptions.MaxPasswordLength) return false;
        byte[] candidate = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), stored.Salt, stored.Iterations, HashAlgorithmName.SHA256, 32);
        return CryptographicOperations.FixedTimeEquals(candidate, stored.Hash);
    }
}

public sealed record PasswordHash(byte[] Salt, byte[] Hash, int Iterations);
