namespace Swimm.Infrastructure.Services;

/// <summary>Пловец соревнования, как он уже лежит в БД, — кандидат на сопоставление.</summary>
public sealed record KnownSwimmerName(string LastName, string FirstName, int BirthYear, string Club);

/// <summary>Итог сопоставления имени из источника с пловцом в БД.</summary>
/// <param name="Matched">
/// false — пары не нашлось, поля разрезаны эвристикой. Импортировать такую строку —
/// значит завести нового пловца, поэтому неопознанные обязаны попадать в отчёт.
/// </param>
public sealed record ResolvedSwimmerName(string LastName, string FirstName, bool Matched);

/// <summary>
/// Сопоставление имени из пособытийного источника loglig с пловцом, уже импортированным по
/// этому соревнованию (шаг 3, docs/data-integrity.md §10).
///
/// Зачем. Сайт печатает имя ОДНОЙ ячейкой в порядке «имя фамилия», у нас поля раздельные,
/// а порядок токенов в источниках не совпадает (PDF отдаёт «фамилия имя»). Разрезать вслепую
/// нельзя: «לי חן עובדיה» — это фамилия «עובדיה» и двойное имя «לי חן», а наивное «первый
/// токен = имя» дало бы нового пловца-двойника вместо существующего.
///
/// Правила, по убыванию надёжности:
/// <list type="number">
/// <item>тот же НАБОР токенов и год рождения — точная пара;</item>
/// <item>токены базы ⊆ токенов источника (или наоборот) при том же годе — у сайта имя бывает
/// полнее, чем в PDF: «אבינעם יצחק גבאי» против «אבינעם גבאי». Берётся только если такой
/// кандидат ОДИН; при нескольких — дополнительно по клубу;</item>
/// <item>то же без «י/ו» внутри слов (полное/дефектное написание: «יוקליס» / «יוקלס») —
/// только единственный кандидат того же года;</item>
/// <item>то же ещё и без «א» внутри слов («יאקימיוק» в листе, «יאקימיאוק» в карточке) — скелет слабее,
/// поэтому только единственный кандидат того же года И того же клуба;</item>
/// <item>не нашлось — режем эвристикой (последний токен = фамилия) и честно помечаем
/// <c>Matched = false</c>.</item>
/// </list>
///
/// Апострофы приводятся к ивритскому гершу: PDF и веб пишут «אנג׳לה» разными символами
/// (U+05F3, ASCII, типографские), и без этого 25 имён из 39 «терялись» на пустом месте.
///
/// Дефис и макаф в двойной фамилии при сравнении — пробел: лист печатает «רבינוביץ-יהב» и «בן-בסט»,
/// карточки — «רבינוביץ יהב» и «בן בסט». Без этого каждый забор стартового листа 16923 заводил этих
/// детей заново (склеивали 23.12 и снова 24.12.2026); импорт протокола то же самое знает как Р79.
/// </summary>
public sealed class LogligSwimmerNameResolver
{
    private readonly Dictionary<string, List<KnownSwimmerName>> _byExactKey = [];
    private readonly List<(HashSet<string> Tokens, KnownSwimmerName Swimmer)> _all = [];

    public LogligSwimmerNameResolver(IEnumerable<KnownSwimmerName> known)
    {
        foreach (var s in known)
        {
            var tokens = Tokenize($"{s.LastName} {s.FirstName}");
            var key = ExactKey(tokens, s.BirthYear);
            if (!_byExactKey.TryGetValue(key, out var list))
                _byExactKey[key] = list = [];
            list.Add(s);
            _all.Add((tokens, s));
        }
    }

    /// <summary>Сопоставить имя из источника; club участвует только как тайбрейк.</summary>
    public ResolvedSwimmerName Resolve(string fullName, int? birthYear, string club)
    {
        var tokens = Tokenize(fullName);
        if (tokens.Count == 0) return new ResolvedSwimmerName(fullName.Trim(), string.Empty, false);

        if (birthYear is int year)
        {
            if (_byExactKey.TryGetValue(ExactKey(tokens, year), out var exact) && exact.Count > 0)
                return Take(exact[0]);

            // Имя источника полнее или беднее нашего — сравниваем по вложенности наборов.
            var candidates = _all
                .Where(x => x.Swimmer.BirthYear == year
                            && (x.Tokens.IsSubsetOf(tokens) || tokens.IsSubsetOf(x.Tokens)))
                .Select(x => x.Swimmer)
                .ToList();

            if (candidates.Count == 1) return Take(candidates[0]);
            if (candidates.Count > 1)
            {
                var sameClub = candidates.Where(c => Normalize(c.Club) == Normalize(club)).ToList();
                if (sameClub.Count == 1) return Take(sameClub[0]);
            }

            // Полное и дефектное написание: «יוקליס» на сайте, «יוקלס» в PDF того же чемпионата
            // (6594). Только единственный кандидат того же года — без тайбрейка по клубу.
            if (candidates.Count == 0)
            {
                var plene = PleneKey(tokens, year);
                var spelled = _all.Where(x => x.Swimmer.BirthYear == year && PleneKey(x.Tokens, year) == plene)
                    .Select(x => x.Swimmer).ToList();
                if (spelled.Count == 1) return Take(spelled[0]);

                // Лишняя «א» в транслитерации. Только при том же клубе: без неё скелеты совпадают чаще.
                if (spelled.Count == 0)
                {
                    var alef = AlefKey(tokens, year);
                    var clubKey = Normalize(club);
                    var sameClub = _all
                        .Where(x => x.Swimmer.BirthYear == year && clubKey.Length > 0
                                    && Normalize(x.Swimmer.Club) == clubKey && AlefKey(x.Tokens, year) == alef)
                        .Select(x => x.Swimmer).ToList();
                    if (sameClub.Count == 1) return Take(sameClub[0]);
                }
            }
        }

        // Пары нет: последний токен — фамилия (порядок источника «имя … фамилия»).
        var ordered = Words(fullName);
        return new ResolvedSwimmerName(
            ordered[^1],
            string.Join(' ', ordered[..^1]),
            false);
    }

    private static ResolvedSwimmerName Take(KnownSwimmerName s) => new(s.LastName, s.FirstName, true);

    private static string ExactKey(IEnumerable<string> tokens, int birthYear) =>
        $"{string.Join(' ', tokens.OrderBy(t => t, StringComparer.Ordinal))}|{birthYear}";

    /// <summary>Ключ без «י/ו» внутри слова (первую букву не трогаем: «יעל» ≠ «על»).</summary>
    private static string PleneKey(IEnumerable<string> tokens, int birthYear) =>
        ExactKey(tokens.Select(t => t[..1] + t[1..].Replace("י", "").Replace("ו", "")), birthYear);

    /// <summary>То же, что <see cref="PleneKey"/>, и ещё без «א» внутри слова.</summary>
    private static string AlefKey(IEnumerable<string> tokens, int birthYear) =>
        ExactKey(tokens.Select(t => t[..1] + t[1..].Replace("י", "").Replace("ו", "").Replace("א", "")), birthYear);

    private static HashSet<string> Tokenize(string name) =>
        [.. Tokenize(name, keepOrder: true)];

    /// <summary>Токены для СРАВНЕНИЯ: дефис и макаф — разделители, как пробел.</summary>
    private static List<string> Tokenize(string name, bool keepOrder) =>
        [.. Normalize(name).Split([' ', '-', '־'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];

    /// <summary>Слова как напечатаны (дефис остаётся внутри слова) — для разрезки, когда пары нет.</summary>
    private static List<string> Words(string name) =>
        [.. Normalize(name).Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];

    /// <summary>Апострофы всех видов → ивритский герш; лишние пробелы убраны.</summary>
    private static string Normalize(string text) => text
        .Replace('\'', '׳')
        .Replace('’', '׳')
        .Replace('‘', '׳')
        .Replace('`', '׳')
        .Trim();
}
