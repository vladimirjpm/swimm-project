using System.Text;
using System.Text.RegularExpressions;

namespace Swimm.Application.Mapping;

/// <summary>
/// Импорт узнаёт клуб, записанный кириллицей чуть иначе (решение Влада 22.12.2026, Р143 в
/// docs/data-integrity.md). Организатор пишет город в каждом протоколе по-своему: «СШ "Олимп" г. Тула»,
/// «г.Тула», «, г.Тула», «СШ "Олимп" Тула» — по точному имени это четыре клуба.
///
/// Ключ снимает только ОФОРМЛЕНИЕ: регистр, кавычки, пробелы, знаки, «ё», «г.» / «г.о.» перед городом,
/// общепринятые сокращения городов (СПб, Н-Н) и форму учреждения в начале («МБУ ДО СШ №18 Уфа» —
/// «СШ №18 г. Уфа»), а латинскую букву внутри русского слова читает как русскую. Других слов не выбрасывает и опечатки не угадывает: «СШ г. Тверь» и
/// «КСШОР №1 г. Тверь», «СШОР "Олимп" Обнинск» и «СШОР "Олимп" Фрязино» остаются разными клубами.
/// Имя без кириллицы ключа не имеет — израильских клубов правило не касается.
/// </summary>
public sealed partial class CyrillicClubNameIndex
{
    /// <summary>Часть протоколов Splash печатает название клуба не длиннее стольких знаков: «СШОР "Академия спорта" Воскрес».</summary>
    public const int PrintedNameLimit = 30;

    private readonly Dictionary<string, int> _byKey = new(StringComparer.Ordinal);
    private readonly List<(string Name, int ClubId)> _names = [];

    /// <param name="clubs">Клубы страны протокола, вместе с надгробиями склеенных: их имена ведут в живой клуб.</param>
    public CyrillicClubNameIndex(IEnumerable<ClubAliasClub> clubs)
    {
        var list = clubs.OrderBy(c => c.Id).ToList();
        var mergedInto = list.ToDictionary(c => c.Id, c => c.MergedIntoId);
        var pseudo = list.Where(c => c.IsPseudo).Select(c => c.Id).ToHashSet();

        // Живые — первыми: тёзка-живой клуб важнее надгробия.
        foreach (var c in list.OrderBy(c => c.MergedIntoId is null ? 0 : 1))
            if (ClubMergeChains.FinalOf(c.Id, mergedInto) is int live && !pseudo.Contains(live))
                Add(c.Name, live);
    }

    /// <summary>Клуб, чьё имя отличается только оформлением. null — такого нет или имя не кириллицей.</summary>
    public int? Find(string? name) =>
        KeyOf(name) is { } key && _byKey.TryGetValue(key, out var id) ? id : null;

    /// <summary>Клуб, заведённый этим же импортом: следующая строка файла может написать его иначе.</summary>
    public void Add(string? name, int clubId)
    {
        if (KeyOf(name) is not { } key) return;
        _byKey.TryAdd(key, clubId);
        _names.Add((name!, clubId));
    }

    /// <summary>
    /// Клуб, чьё имя протокол напечатал обрезанным. null — не нашёлся или подходит больше одного: тогда не угадываем.
    /// Звать после <see cref="Find"/> и только для файла, который режет имена (<see cref="FileCutsNames"/>).
    /// </summary>
    public int? FindTruncated(string? name)
    {
        if (KeyOf(name) is null) return null;
        var found = _names.Where(c => IsTruncationOf(name, c.Name))
            .Select(c => c.ClubId).Distinct().Take(2).ToList();
        return found.Count == 1 ? found[0] : null;
    }

    /// <summary>
    /// Файл режет имена: ровно в <see cref="PrintedNameLimit"/> знаков их больше, чем длиннее. Одно-два целых
    /// длинных имени бывают и там (Казань 2024: 6 против 1). Где длинных больше, имена напечатаны целиком, и
    /// «Федерация плавания г. Мурманск» — не обрывок «…г. Мурманской обл.» (Казань 2026: 2 против 27).
    /// </summary>
    public static bool FileCutsNames(IEnumerable<string?> clubNames)
    {
        var lengths = clubNames.Select(n => n?.Trim() ?? "").Distinct(StringComparer.Ordinal).Select(n => n.Length).ToList();
        return lengths.Count(l => l == PrintedNameLimit) > lengths.Count(l => l > PrintedNameLimit);
    }

    /// <summary>
    /// <paramref name="cut"/> — первые <see cref="PrintedNameLimit"/> знаков имени <paramref name="full"/> с точностью
    /// до оформления. Сокращение на обрыве («…волна" СП» от «СПб») не раскрыть, поэтому сверяем и без раскрытия.
    /// </summary>
    public static bool IsTruncationOf(string? cut, string? full)
    {
        if (cut?.Trim().Length != PrintedNameLimit) return false;
        cut = CutTownRx().Replace(cut.Trim(), "");
        return IsPrefix(KeyOf(cut), KeyOf(full)) || IsPrefix(KeyOf(cut, expand: false), KeyOf(full, expand: false));

        static bool IsPrefix(string? a, string? b) =>
            a != null && b != null && b.Length > a.Length && b.StartsWith(a, StringComparison.Ordinal);
    }

    /// <summary>Ключ сравнения; null — в имени нет кириллицы.</summary>
    public static string? KeyOf(string? name) => KeyOf(name, expand: true);

    private static string? KeyOf(string? name, bool expand)
    {
        if (string.IsNullOrWhiteSpace(name) || !CyrillicRx().IsMatch(name)) return null;

        var s = MixedWordRx().Replace(name, m => WithCyrillicLetters(m.Value)).ToLowerInvariant().Replace('ё', 'е');
        s = GluedReactionRx().Replace(s, "");
        s = WithoutLegalForm(s);
        s = DistrictTownRx().Replace(s, " ");
        s = TownRx().Replace(s, " ");
        if (expand)
        {
            s = PetersburgRx().Replace(s, "санкт-петербург");
            s = NizhnyRx().Replace(s, "нижний новгород");
            s = VelikyRx().Replace(s, "великий новгород");
            s = DistrictRx().Replace(s, "района");
        }

        var key = new StringBuilder(s.Length);
        foreach (var ch in s)
            if (char.IsLetterOrDigit(ch)) key.Append(ch);
        return key.Length > 0 ? key.ToString() : null;
    }

    private const string LatinLookalikes = "ABCEHKMOPTXYaceopxy";
    private const string CyrillicLetters = "АВСЕНКМОРТХУасеорху";

    /// <summary>«CШОР» с латинской «C» — «СШОР». Целиком латинские слова (KOLOS) сюда не попадают.</summary>
    private static string WithCyrillicLetters(string word) => string.Concat(word.Select(ch =>
        LatinLookalikes.IndexOf(ch) is >= 0 and var i ? CyrillicLetters[i] : ch));

    /// <summary>
    /// Без «МБУ», «МАУ», «МКУ», «МУ», «МАОУ», «МБОУ», «ДО» в начале. Если остаётся одно слово без номера («МАУ ДО Кострома»),
    /// форму не снимаем: одного города мало, чтобы узнать клуб.
    /// </summary>
    private static string WithoutLegalForm(string name)
    {
        var rest = name[LegalFormRx().Match(name).Length..];
        return WordRx().Count(TownRx().Replace(rest, " ")) >= 2 ? rest : name;
    }

    [GeneratedRegex(@"^\W*(?:(?:маоу|мбоу|мбу|мау|мку|му)(?!\w)\W*)?(?:до(?!\w)\W*)?")]
    private static partial Regex LegalFormRx();

    /// <summary>Слово, где есть и кириллица, и латиница.</summary>
    [GeneratedRegex(@"(?=\w*\p{IsCyrillic})(?=\w*[A-Za-z])\w+")]
    private static partial Regex MixedWordRx();

    [GeneratedRegex(@"\w+")]
    private static partial Regex WordRx();

    [GeneratedRegex(@"\p{IsCyrillic}")]
    private static partial Regex CyrillicRx();

    /// <summary>Время реакции, приклеенное старой читалкой: «г. Кемерово+0,69».</summary>
    [GeneratedRegex(@"[+-]\d,\d{2}$")]
    private static partial Regex GluedReactionRx();

    /// <summary>«г.о. Фрязино», «г. о. Фрязино» — городской округ.</summary>
    [GeneratedRegex(@"(?<!\w)г\s*\.\s*о\s*\.")]
    private static partial Regex DistrictTownRx();

    /// <summary>«г. Тула», «г.Тула» и опечатка «г,Санкт-Петербург».</summary>
    [GeneratedRegex(@"(?<!\w)г\s*[.,]")]
    private static partial Regex TownRx();

    /// <summary>«г» или «г.», на котором имя оборвалось.</summary>
    [GeneratedRegex(@"[\s,]г\.?$")]
    private static partial Regex CutTownRx();

    [GeneratedRegex(@"(?<!\w)спб(?!\w)")]
    private static partial Regex PetersburgRx();

    [GeneratedRegex(@"(?<!\w)н\s*-\s*н(?!\w)|(?<!\w)н\s*\.\s*новгород(?!\w)")]
    private static partial Regex NizhnyRx();

    [GeneratedRegex(@"(?<!\w)в\s*\.\s*новгород(?!\w)")]
    private static partial Regex VelikyRx();

    [GeneratedRegex(@"(?<!\w)р-на(?!\w)")]
    private static partial Regex DistrictRx();
}
