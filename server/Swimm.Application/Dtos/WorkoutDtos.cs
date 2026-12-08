using System.Text.Json.Serialization;

namespace Swimm.Application.Dtos;

// Workout занятия (docs/plans/trainings-coach-flow-plan.md, §5.5, CF6): один документ при плане
// дорожек, публикуется вместе с ним. Строка — упражнение, колонки — уровни группы: у уровня своё
// время выхода и, если надо, своё число повторов. snake_case, как у всей ручки lane-plans.
// Итоговые метры сервер не хранит и не считает — их считает клиент.

/// <summary>Workout занятия: заметка и сеты по порядку.</summary>
public sealed class WorkoutDto
{
    [JsonPropertyName("note")]
    public string? Note { get; set; }

    [JsonPropertyName("sets")]
    public List<WorkoutSetDto> Sets { get; set; } = [];

    /// <summary>
    /// Потоки занятия (01.12.2026, «אימון תחרויות»): в одном занятии идут две программы — заплывы
    /// на дорожках 3–7 и обычная тренировка на 1, 2, 8 — и кто в какой, от уровня не зависит.
    /// Поток — название и номера его дорожек; сет называет свой поток ключом (<see cref="WorkoutSetDto.Stream"/>).
    /// null — потоков нет, один workout на всех (в JSON не пишется, старые документы не меняются).
    /// </summary>
    [JsonPropertyName("streams")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<WorkoutStreamDto>? Streams { get; set; }
}

/// <summary>Поток занятия: ключ (на него ссылаются сеты), название тренера и дорожки потока.</summary>
public sealed class WorkoutStreamDto
{
    [JsonPropertyName("key")]
    public string Key { get; set; } = "";

    [JsonPropertyName("title")]
    public string? Title { get; set; }

    /// <summary>Номера дорожек плана, которые плывут этот поток. Дорожка — не более чем в одном потоке.</summary>
    [JsonPropertyName("lanes")]
    public List<int> Lanes { get; set; } = [];

    /// <summary>
    /// Вид потока (этап 3): <see cref="WorkoutStreamKind.Race"/> — «заплывы»: на его дорожках люди стоят
    /// не списком, а клетками сетки «заплыв × дорожка» (<c>LanePlanSwimmer.HeatNo</c>). null — обычный
    /// поток (в JSON не пишется, документы этапов 1–2 не меняются).
    /// </summary>
    [JsonPropertyName("kind")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Kind { get; set; }

    /// <summary>Число заплывов потока «заплывы» (1..<c>WorkoutRules.MaxHeats</c>); у обычного — null.</summary>
    [JsonPropertyName("heats")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Heats { get; set; }
}

/// <summary>Вид потока занятия (<see cref="WorkoutStreamDto.Kind"/>).</summary>
public static class WorkoutStreamKind
{
    /// <summary>Заплывы на время: сетка «заплыв × дорожка».</summary>
    public const string Race = "race";
}

/// <summary>Сет: название, сколько раз повторить весь сет и кому он (null — всем уровням).</summary>
public sealed class WorkoutSetDto
{
    [JsonPropertyName("title")]
    public string? Title { get; set; }

    /// <summary>Повтор сета целиком («2X» со скобкой на листе); 1 — один раз.</summary>
    [JsonPropertyName("repeat")]
    public int Repeat { get; set; } = 1;

    /// <summary>null — сет плывут все уровни; список — только названные (галочки над колонками).</summary>
    [JsonPropertyName("level_ids")]
    public List<int>? LevelIds { get; set; }

    /// <summary>
    /// Главный сет (תרגיל מרכזי) — его отмечает тренер галочкой «Main set»; главных может быть несколько.
    /// При <c>false</c> в JSON не пишется: старые документы без поля читаются как false и не меняются
    /// от пересохранения (docs/plans/workout-print-plan.md, §3.1).
    /// </summary>
    [JsonPropertyName("main")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Main { get; set; }

    /// <summary>
    /// Ключ потока (<see cref="WorkoutDto.Streams"/>), которому принадлежит сет; null — сет плывут
    /// все потоки. Отбор по уровню (<see cref="LevelIds"/>) действует внутри потока как обычно.
    /// </summary>
    [JsonPropertyName("stream")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Stream { get; set; }

    /// <summary>
    /// «Timed» (этап 4 потоков): строки сета — старты заплывов, по ним тренер вводит результаты в сетке
    /// (<c>RaceStarts</c>). Имеет смысл только у сета потока «заплывы» — у остальных сбрасывается.
    /// При <c>false</c> в JSON не пишется: документы этапов 1–3 не меняются.
    /// </summary>
    [JsonPropertyName("timed")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Timed { get; set; }

    [JsonPropertyName("lines")]
    public List<WorkoutLineDto> Lines { get; set; } = [];
}

/// <summary>Строка сета: «4 × 100 free 2-3V» и время выхода по уровням.</summary>
public sealed class WorkoutLineDto
{
    /// <summary>Повторов; 1 — одна дистанция.</summary>
    [JsonPropertyName("reps")]
    public int Reps { get; set; } = 1;

    /// <summary>
    /// Как печатать повторы на листе (08.12.2026): тренер пишет их диапазоном на группу уровней
    /// («200X2-3»). <see cref="Reps"/> остаётся числом — по нему считаются метры, — а здесь запись
    /// тренера без скобок («2-3»): печатный лист ставит её вместо числа — «(2-3)×200». На сайте число остаётся:
    /// «3×200», запись — серой подписью рядом, «3×200 (2-3)». null — печатать число (в JSON не пишется, старые
    /// документы не меняются).
    /// </summary>
    [JsonPropertyName("reps_print")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? RepsPrint { get; set; }

    /// <summary>Метров в одном повторе; null — строка без дистанции (отдых, пояснение).</summary>
    [JsonPropertyName("distance")]
    public int? Distance { get; set; }

    [JsonPropertyName("text")]
    public string? Text { get; set; }

    /// <summary>Зона интенсивности как на листе: «2V», «2-3V».</summary>
    [JsonPropertyName("intensity")]
    public string? Intensity { get; set; }

    /// <summary>Ключ — id уровня группы (<c>HubGroupLevel.Id</c>). У подуровней своих времён нет.</summary>
    [JsonPropertyName("per_level")]
    public Dictionary<int, WorkoutCellDto>? PerLevel { get; set; }
}

/// <summary>Ячейка уровня: время выхода строкой и своё число повторов (перекрывает строку).</summary>
public sealed class WorkoutCellDto
{
    /// <summary>Строкой: на листе встречаются «:35», «1:40», «2:30-40», «rest :20».</summary>
    [JsonPropertyName("send_off")]
    public string? SendOff { get; set; }

    /// <summary>Своё число повторов уровня («3 או 100X4»); null — как у строки.</summary>
    [JsonPropertyName("reps")]
    public int? Reps { get; set; }
}

/// <summary>Тело <c>PUT …/lane-plans/{date}/workout</c>: <c>workout</c> null или пустой — стереть.</summary>
public sealed class WorkoutInputDto
{
    [JsonPropertyName("workout")]
    public WorkoutDto? Workout { get; set; }
}
