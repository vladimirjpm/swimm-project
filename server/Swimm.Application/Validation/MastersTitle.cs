namespace Swimm.Application.Validation;

/// <summary>
/// Мастерское ли название соревнования. Одно правило на парсер протокола
/// (<c>IsrOrgParser.IsMastersFile</c>) и на подбор категорий превью
/// (<see cref="CategoryNameMatcher"/>) — раньше у каждого был свой список слов, и оба знали
/// только множественное «מאסטרס» / «מסטרס».
///
/// Федерация пишет и в единственном числе: «ליגה מאסטר פאסטר» (compID 1505, 08.03.2024) приехала
/// обычным стартом — без флага <c>IsMasters</c> и категории Masters, хотя 135 из 141 строки в
/// мастерс-полосах (04.12.2026). Поэтому ищем основу «מאסטר»: она покрывает и «מאסטרס», и
/// «למאסטרס». Английское — только «masters»: «master» цеплял бы «Masterclass».
/// </summary>
public static class MastersTitle
{
    public static bool Is(string? title) =>
        !string.IsNullOrEmpty(title)
        && (title.Contains("מאסטר", StringComparison.Ordinal)
            || title.Contains("מסטרס", StringComparison.Ordinal)
            || title.Contains("masters", StringComparison.OrdinalIgnoreCase));
}
