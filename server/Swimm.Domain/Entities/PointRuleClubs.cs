using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Swimm.Domain.Entities;

/// <summary>
/// Правило начисления клубных очков: версия, область применения, шкала мест.
/// </summary>
public class PointRuleClubs : IPointRule
{
    [Key]
    [DatabaseGenerated(DatabaseGeneratedOption.Identity)]
    public int Id { get; set; }

    /// <summary>Идентификатор версии правила, напр. "2025.01" или "2025.01-masters".</summary>
    [MaxLength(50)]
    public string Version { get; set; } = string.Empty;

    /// <summary>Дата вступления правила в силу.</summary>
    public DateOnly EffectiveFrom { get; set; }

    /// <summary>Человекочитаемое описание правила.</summary>
    [MaxLength(300)]
    public string? Description { get; set; }

    /// <summary>Область применения: "all", "masters", "non-masters".</summary>
    [MaxLength(20)]
    public string Scope { get; set; } = string.Empty;

    /// <summary>Очки по умолчанию для мест за пределами шкалы.</summary>
    public int DefaultPoints { get; set; }

    /// <summary>Максимальное место, за которое начисляются очки (null = без ограничения).</summary>
    public int? MaxScoringPlace { get; set; }

    /// <summary>Множитель очков за эстафету (регламент бугрим п.17: «ניקוד כפול»).
    /// Заменяет хардкод basePoints * 2 в ResultRepository.</summary>
    public int RelayMultiplier { get; set; } = 2;

    /// <summary>Правило участвует только в явной привязке к соревнованию и никогда —
    /// в подборе по дате/scope (см. PointRuleSwimmers.ManualOnly).</summary>
    public bool ManualOnly { get; set; }

    // ── Зачёт «по заплыву целиком» (схема Красного моря, Эйлат, 07.10.2026) ────────────
    // Эти три поля нельзя посчитать по месту одной строки: нужен весь заплыв. Пока все три
    // пусты, правило считается построчно, как раньше (PointRulesClubsScoring.NeedsContext).

    /// <summary>Вес ОБЩЕЙ категории: абсолютное место по времени среди всех возрастов дисциплины
    /// (внутри пола) приносит очки шкалы × этот вес — сверх очков возрастной категории.
    /// Красное море: шкала 3/2/1, вес 2 → общая 6/4/2. null — общей категории нет. Секции
    /// протокола «כללי» (программа mix-…/open) при этом возрастной категорией не считаются.</summary>
    public int? OverallMultiplier { get; set; }

    /// <summary>Минимум стартовавших в категории (NS/DNS не в счёт), при котором она приносит
    /// очки. Красное море: «בתנאי שהיו לפחות 3 משתתפים בקטגוריה». null — без порога.</summary>
    public int? MinEntrants { get; set; }

    /// <summary>Зачётные дистанции через запятую («1600»); остальные заплывы соревнования очков
    /// не приносят. Красное море — один заплыв из пяти. null/пусто — все дистанции.</summary>
    [MaxLength(100)]
    public string? Distances { get; set; }

    /// <summary>Возрастные категории, которые правило строит САМО по году рождения («12-13,14-15,
    /// 16-17,18-19»; возраст — <c>SeasonMath.AgeInSeason</c>): место в категории — по времени
    /// среди её пловцов, протокольная секция и место не нужны. Красное море 2025: официальный
    /// протокол loglig категорий не печатает (только общее место), а регламент делит по году
    /// рождения — так же, как протокол хронометража 4sport. Вне полос — только общая категория.
    /// null — категории берутся из протокола (<c>Results.EventCategory</c> + место).</summary>
    [MaxLength(100)]
    public string? AgeBands { get; set; }

    /// <summary>Схема деления очков на несколько зачётов (<c>ClubPointDivisions</c>): «youth-adult» —
    /// чемпионат «לנוער ובוגרים», юниорам очки за утро по возрастам, взрослым — за вечер по общему
    /// месту. null — зачёт один. Считает <c>YouthAdultClubPoints</c>, соревнование нужно целиком.</summary>
    [MaxLength(30)]
    public string? DivisionScheme { get; set; }

    /// <summary>Страна, чьё это правило (решение Влада 21.12.2026: в базе появились соревнования
    /// России, а шкалы очков у стран разные). null — без страны, годится соревнованию любой страны.
    /// Подбор по дате (<c>CompetitionRuleResolver</c>) правило чужой страны не берёт; явная привязка
    /// к соревнованию страну не проверяет.</summary>
    public int? CountryId { get; set; }

    [ForeignKey(nameof(CountryId))]
    public Country? Country { get; set; }

    // ── Способ зачёта (решение Влада 21.12.2026: «в другой стране могут быть другие системы») ──
    // Чем страна отличается от Израиля, задаётся ПРАВИЛОМ этой страны, а не веткой в коде:
    // для новой страны достаточно завести правило с нужным способом.

    /// <summary>Из чего складываются очки клуба (<see cref="ClubScoringMethods"/>): «places» —
    /// за место по шкале правила (Израиль); «swimmer-points» — сумма очков пловцов, напечатанных
    /// в протоколе (<c>Results.SeriesPoints</c>; Россия — личный зачёт многоборья, шкала не нужна);
    /// «medals» — клубных очков нет, клубы стоят по медалям, шкала правила — вес медали.</summary>
    [MaxLength(30)]
    public string ScoringMethod { get; set; } = ClubScoringMethods.Places;

    /// <summary>Зачёт по этому правилу — НАШ, организатор клубного зачёта не ведёт: витрина
    /// ставит чип «Unofficial» всегда, даже при явной привязке правила к соревнованию.</summary>
    public bool IsUnofficial { get; set; }

    /// <summary>Пояснение для посетителя рядом с зачётом (английский, как весь интерфейс):
    /// из чего сложены очки и почему зачёт неофициальный. null — стандартная подпись.</summary>
    [MaxLength(300)]
    public string? PublicNote { get; set; }

    /// <summary>Строки шкалы: место → очки.</summary>
    public ICollection<PointRuleClubsEntry> Entries { get; set; } = [];
}

/// <summary>Способы клубного зачёта (<see cref="PointRuleClubs.ScoringMethod"/>).</summary>
public static class ClubScoringMethods
{
    /// <summary>Очки за место по шкале правила.</summary>
    public const string Places = "places";

    /// <summary>Сумма очков пловцов, напечатанных в протоколе.</summary>
    public const string SwimmerPoints = "swimmer-points";

    /// <summary>По медалям (решение Влада 24.12.2026): очков у клубов нет, шкала правила
    /// (10000/100/1) — вес медали для порядка и места клуба. Наружу вес не отдаём нигде.</summary>
    public const string Medals = "medals";

    public static bool IsSwimmerPoints(string? method) => method == SwimmerPoints;

    public static bool IsMedals(string? method) => method == Medals;

    public static bool IsKnown(string? method) => method is Places or SwimmerPoints or Medals;

    /// <summary>Возрастную группу строки печатает протокол (а не наша лестница категорий).</summary>
    public static bool UsesProtocolAgeGroups(string? method) => IsSwimmerPoints(method) || IsMedals(method);
}
