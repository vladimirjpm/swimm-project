namespace Swimm.Application.Abstractions;

/// <summary>
/// Отображаемые имена пользователей по id — для админских страниц, где запись знает только номер
/// (/Admin/ApiProtection: id вошедшего клиента из записей сайта).
/// </summary>
public interface IAppUserNames
{
    /// <summary>Id → отображаемое имя; пользователя с таким id нет — ключа в ответе нет.</summary>
    Task<IReadOnlyDictionary<int, string>> GetAsync(IReadOnlyCollection<int> ids, CancellationToken ct = default);
}
