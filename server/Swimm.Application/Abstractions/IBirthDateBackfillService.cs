namespace Swimm.Application.Abstractions;

/// <summary>
/// Разовое заполнение <c>Swimmers.FullBirthDate</c> из уже внесённых протоколов внешних источников (Р147).
/// Самих дат отчёт не содержит — только числа и номера карточек.
/// </summary>
public interface IBirthDateBackfillService
{
    Task<BirthDateBackfillReport> RunAsync(bool apply, CancellationToken ct = default);
}

/// <param name="Protocols">Строка на протокол: сколько строк с датой и сколько нашлось в базе.</param>
/// <param name="Filled">Карточек, которым дата записана (в пробном прогоне — записалась бы).</param>
/// <param name="AlreadySet">Карточек, где эта дата уже стоит.</param>
/// <param name="Mixed">Карточки, по чьим заплывам напечатаны РАЗНЫЕ даты: два человека или опечатка — не пишем.</param>
/// <param name="Conflicting">Карточки, где уже стоит другая дата, — не пишем.</param>
/// <param name="SamePerson">Карточки с одним именем и одной датой — вероятные дубли.</param>
public sealed record BirthDateBackfillReport(
    IReadOnlyList<string> Protocols, int Filled, int AlreadySet,
    IReadOnlyList<string> Mixed, IReadOnlyList<int> Conflicting, IReadOnlyList<string> SamePerson);
