using System;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Swimm.Application.Dtos;
using UglyToad.PdfPig;

namespace Swimm.Parsing.Parsers.Loglig;

/// <summary>
/// Общий стартовый лист дня loglig («SL», <c>GenerateSwimmingAllStartList</c>) → пусто или отпечаток.
/// Отпечаток — SHA-256 текста страниц, а не байтов файла: в PDF зашита дата создания
/// (<c>CreationDate</c> в Info), и байты меняются на каждый запрос, даже если посев тот же.
/// Чистая функция: сети нет, тесты гоняют её на байтах.
/// </summary>
public static class LogligStartListSheet
{
    public static LogligStartListSheetDto Read(DateOnly day, byte[] bytes)
    {
        // Посева нет — loglig отвечает 200 с пустым телом (иногда с переводом строки).
        if (bytes.Length == 0 || bytes.All(b => b is (byte)' ' or (byte)'\r' or (byte)'\n' or (byte)'\t'))
            return new LogligStartListSheetDto(day, true, null);

        if (bytes.Length < 4 || bytes[0] != '%' || bytes[1] != 'P' || bytes[2] != 'D' || bytes[3] != 'F')
            throw new InvalidOperationException(
                $"loglig: общий стартовый лист за {day:dd.MM.yyyy} пришёл не PDF и не пустой — экспорт «SL» изменился.");

        return new LogligStartListSheetDto(day, false, Fingerprint(bytes), bytes);
    }

    /// <summary>SHA-256 (hex) текста всех страниц по порядку; дата создания файла в него не входит.</summary>
    public static string Fingerprint(byte[] pdf)
    {
        using var doc = PdfDocument.Open(pdf);
        var text = new StringBuilder();
        foreach (var page in doc.GetPages())
            text.Append(page.Text).Append('\n');
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
    }
}
