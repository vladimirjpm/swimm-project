using System.Security.Cryptography;
using System.Text;

namespace Swimm.Application.Inbox;

/// <summary>
/// Ключ API «что качать» (docs/plans/azure-inbox-plan.md §7-бис): как выглядит, как из него
/// получается отпечаток для базы и как его сверять. Чистые функции — проверяются тестом.
///
/// Вид: 8 групп по 4 знака Crockford base32 (<c>7K3Q-…-M2XD</c>) — 32 знака × 5 бит = 160 бит
/// случайности (план требует ≥ 128; 4 группы = 80 бит мало). Алфавит без I, L, O, U: ключ
/// диктуют и переписывают руками, а при вводе спутанные знаки прощаем (O → 0, I/L → 1).
/// </summary>
public static class InboxKeyRules
{
    /// <summary>Crockford base32: цифры и буквы без I, L, O, U.</summary>
    public const string Alphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";

    public const int Groups = 8;
    public const int GroupLength = 4;
    public const int KeyLength = Groups * GroupLength;

    /// <summary>Длина отпечатка: SHA-256 в hex.</summary>
    public const int HashLength = 64;

    /// <summary>Новый ключ в виде для человека (с дефисами). Показывается один раз.</summary>
    public static string Generate()
    {
        // 32 знака из 32-символьного алфавита: байт & 31 даёт ровное распределение без смещения.
        Span<byte> bytes = stackalloc byte[KeyLength];
        RandomNumberGenerator.Fill(bytes);
        var sb = new StringBuilder(KeyLength + Groups - 1);
        for (var i = 0; i < KeyLength; i++)
        {
            if (i > 0 && i % GroupLength == 0) sb.Append('-');
            sb.Append(Alphabet[bytes[i] & 31]);
        }
        return sb.ToString();
    }

    /// <summary>
    /// Ключ из адреса/заголовка → канонический вид (32 знака без дефисов, верхний регистр).
    /// null — это не ключ (не та длина, чужие знаки): в базу с таким не ходим.
    /// </summary>
    public static string? Normalize(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw) || raw.Length > 100) return null;
        var sb = new StringBuilder(KeyLength);
        foreach (var ch in raw)
        {
            if (ch is '-' or ' ' or '\t') continue;
            var c = char.ToUpperInvariant(ch) switch
            {
                'O' => '0',
                'I' or 'L' => '1',
                var other => other,
            };
            if (Alphabet.IndexOf(c) < 0) return null;
            sb.Append(c);
        }
        return sb.Length == KeyLength ? sb.ToString() : null;
    }

    /// <summary>Отпечаток канонического ключа для базы: SHA-256, hex нижним регистром.</summary>
    public static string Hash(string normalizedKey) =>
        Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(normalizedKey))).ToLowerInvariant();

    /// <summary>
    /// Совпадает ли отпечаток предъявленного ключа с хранимым — за константное время (план
    /// §7-бис): время ответа не подсказывает, сколько первых знаков угадано.
    /// </summary>
    public static bool HashEquals(string candidateHash, string storedHash) =>
        candidateHash.Length == HashLength && storedHash.Length == HashLength
        && CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(candidateHash), Encoding.ASCII.GetBytes(storedHash));
}
