using System.Text.Json.Serialization;

namespace Swimm.Application.Dtos;

// Результаты заплывов занятия (потоки занятия, этап 4; docs/plans/trainings-coach-flow-plan.md, §5.5):
// тренер вводит времена в сетке «заплыв × дорожка», они ложатся во времена тренировки
// (Sys_TrainingResults). Клетку ответ не называет: время принадлежит пловцу, сетка находит его по
// тому, кто стоит в клетке. snake_case, как у всей ручки lane-plans.

/// <summary>Старт заплывов: номер внутри потока, дистанция и место во временах тренировки.</summary>
public sealed class RaceStartDto
{
    /// <summary>Ключ потока «заплывы» (<c>WorkoutStreamDto.Key</c>) — у каждой сетки свои старты.</summary>
    [JsonPropertyName("stream")]
    public string Stream { get; set; } = "";

    /// <summary>Номер старта в потоке (1..) — им же старт называют при записи.</summary>
    [JsonPropertyName("no")]
    public int No { get; set; }

    [JsonPropertyName("distance")]
    public int Distance { get; set; }

    /// <summary>Сет и порядок во временах тренировки («Sets &amp; times» покажет его как «set.order»).</summary>
    [JsonPropertyName("set")]
    public int SetNo { get; set; }

    [JsonPropertyName("order")]
    public int OrderNo { get; set; }
}

/// <summary>Время пловца на старте. Старт — парой <c>set</c> + <c>order</c> (<see cref="RaceStartDto"/>).</summary>
public sealed class RaceTimeDto
{
    [JsonPropertyName("swimmer_id")]
    public int SwimmerId { get; set; }

    [JsonPropertyName("set")]
    public int SetNo { get; set; }

    [JsonPropertyName("order")]
    public int OrderNo { get; set; }

    /// <summary>Как записано («1:29», «0:32.3»).</summary>
    [JsonPropertyName("time")]
    public string Time { get; set; } = "";

    [JsonPropertyName("time_ms")]
    public int? TimeMs { get; set; }

    /// <summary>Имя стиля таблицы <c>Styles</c>: freestyle, backstroke, breaststroke, butterfly, individual_medley.</summary>
    [JsonPropertyName("style")]
    public string Style { get; set; } = "";

    /// <summary>Старт с прыжка (Р131); false — из воды или неизвестно.</summary>
    [JsonPropertyName("dive")]
    public bool Dive { get; set; }
}

/// <summary>Старты и времена заплывов занятия — тренеру (ввод) и участнику (времена в сетке «Races»).</summary>
public sealed class RaceTimesDto
{
    [JsonPropertyName("starts")]
    public List<RaceStartDto> Starts { get; set; } = [];

    /// <summary>Времена на этих стартах — всех пловцов сессии, не только стоящих в сетке.</summary>
    [JsonPropertyName("times")]
    public List<RaceTimeDto> Times { get; set; } = [];

    /// <summary>Зритель может вводить: управляющий, занятие не в будущем, план не архив дня.</summary>
    [JsonPropertyName("can_enter")]
    public bool CanEnter { get; set; }

    /// <summary>Почему вводить нельзя, хотя зритель — управляющий (занятие ещё впереди); иначе null.</summary>
    [JsonPropertyName("blocked")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Blocked { get; set; }
}

/// <summary>Одно время в запросе записи: пустое <c>time</c> — стереть результат этого старта.</summary>
public sealed class RaceTimeEntryDto
{
    /// <summary>Номер старта в потоке пловца (<see cref="RaceStartDto.No"/>).</summary>
    [JsonPropertyName("no")]
    public int No { get; set; }

    /// <summary>Как набрано: «129», «1:29», «32.3» (<c>RaceTimeText</c>); пусто или null — стереть.</summary>
    [JsonPropertyName("time")]
    public string? Time { get; set; }

    /// <summary>Стиль; не прислан — вольный.</summary>
    [JsonPropertyName("style")]
    public string? Style { get; set; }

    [JsonPropertyName("dive")]
    public bool Dive { get; set; }
}

/// <summary>Тело <c>PUT …/lane-plans/{key}/race-times/{swimmerId}</c>: старты, не названные здесь, не меняются.</summary>
public sealed class RaceTimesInputDto
{
    [JsonPropertyName("entries")]
    public List<RaceTimeEntryDto> Entries { get; set; } = [];
}

/// <summary>Итог записи: <see cref="Status"/> 0 — успех (свежие времена в <see cref="Times"/>), иначе HTTP-код отказа.</summary>
public sealed class RaceTimesSaveResult
{
    public int Status { get; private init; }
    public string? Error { get; private init; }
    public RaceTimesDto? Times { get; private init; }

    public static RaceTimesSaveResult Ok(RaceTimesDto times) => new() { Times = times };
    public static RaceTimesSaveResult Fail(int status, string error) => new() { Status = status, Error = error };
}
