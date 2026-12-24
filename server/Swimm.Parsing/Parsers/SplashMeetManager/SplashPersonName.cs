using System.Globalization;

namespace Swimm.Parsing.Parsers.SplashMeetManager;

/// <summary>
/// Имя пловца: где кончается фамилия и как его писать. Фамилия напечатана прописными («ПЕРВЫЙ Глеб»)
/// или отделена запятой («ПЕРВЫЙ, Глеб», 2016).
/// </summary>
internal static class SplashPersonName
{
    private static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");

    /// <summary>Фамилия и имя как напечатаны, без смены регистра.</summary>
    public static (string Last, string First) Split(string full)
    {
        if (full.Split(',', 2, StringSplitOptions.TrimEntries) is [{ Length: > 0 } beforeComma, { Length: > 0 } afterComma])
            return (beforeComma, afterComma);

        // Бывают двойные фамилии и «В.» вместо имени.
        var words = full.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var n = words.TakeWhile(IsUpperWord).Count();
        if (n == words.Length && n > 1) n--;       // всё прописными: последнее слово — имя
        if (n == 0 && words.Length > 0) n = 1;
        return (string.Join(' ', words[..n]), string.Join(' ', words[n..]));
    }

    /// <summary>«ВТОРАЯ-ТРЕТЬЯ» → «Вторая-Третья»: прописные в протоколе — способ выделить фамилию.</summary>
    public static string LastName(string printed) => string.Join(' ', printed
        .Split(' ', StringSplitOptions.RemoveEmptyEntries)
        .Select(word => string.Join('-', word.Split('-').Select(part => Capital(part.ToLower(Ru))))));

    /// <summary>Имя — как напечатано, только первая буква всегда прописная («ПЕРВАЯ, анна», 2016).</summary>
    public static string FirstName(string printed) => Capital(printed.Trim());

    private static string Capital(string s) => s.Length == 0 ? s : char.ToUpper(s[0], Ru) + s[1..];

    private static bool IsUpperWord(string w) =>
        w.Count(char.IsLetter) > 1 && w.Where(char.IsLetter).All(char.IsUpper);
}
