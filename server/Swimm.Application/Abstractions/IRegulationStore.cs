using Swimm.Application.Dtos;

namespace Swimm.Application.Abstractions;

/// <summary>
/// Сохранённый разбор регламента (תקנון) по compID (<c>CompetitionMeetInfo</c>, 09.12.2026). Регламент лежит на
/// loglig.com:2053; пока тот закрыт, админ грузит PDF руками — и пачка, results-auto и шаг «§ Регламент»
/// строки «Входящих» берут разбор отсюда, а не ходят в loglig. Сохранение сбрасывает проверку results-auto
/// у строки, чтобы следующий тик посмотрел её заново.
/// </summary>
public interface IRegulationStore
{
    /// <summary>Сохранённый разбор (Found = true); null — не сохранён.</summary>
    Task<RegulationFetchDto?> GetAsync(int orgCompId, CancellationToken ct = default);

    /// <summary>Сохранённый, иначе забрать с loglig (и сохранить найденный). Нет ни того, ни loglig-id — null.</summary>
    Task<RegulationFetchDto?> GetOrFetchAsync(int orgCompId, int? logligId, CancellationToken ct = default);

    /// <summary>Забрать с loglig заново (кнопка «Проверить»); найден — сохранить.</summary>
    Task<RegulationFetchDto> FetchAsync(int orgCompId, int logligId, CancellationToken ct = default);

    /// <summary>Разобрать PDF от админа и сохранить (кнопка «Из PDF»). Не разобрался — Found = false, ничего не пишет.</summary>
    Task<RegulationFetchDto> UploadAsync(int orgCompId, byte[] pdf, string fileName, CancellationToken ct = default);
}
