using Swimm.Application.Dtos;

namespace Swimm.Application.Abstractions;

/// <summary>
/// Разбор PDF общего стартового листа дня loglig («SL») в заявки. Чистая функция над байтами,
/// реализация — в Swimm.Parsing (PdfPig). Бросает <see cref="InvalidOperationException"/>, если
/// файл не PDF или в нём нет ни одной таблицы стартового листа.
/// </summary>
public interface IStartListPdfParser
{
    LogligStartListPdfDto Parse(byte[] pdf);
}
