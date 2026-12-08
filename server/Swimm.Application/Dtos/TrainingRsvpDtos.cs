using System.Text.Json.Serialization;

namespace Swimm.Application.Dtos;

/// <summary>
/// Ответы на одно занятие группы (docs/plans/entity-hero-roles-plan.md, Ш2) —
/// <c>GET/PUT /api/hub-groups/{id}/rsvp/{session}</c>. ЛИЧНЫЙ ответ: только участникам и
/// управляющим, без кэша. В общий (кэшируемый) ответ страницы группы не попадает ничего
/// отсюда — ни свой ответ, ни имена: состав участников-аккаунтов приватный.
/// </summary>
public sealed class TrainingRsvpDto
{
    /// <summary>Ключ занятия <c>yyyy-MM-dd-HHmm</c> (<c>TrainingRsvpRules.SessionKey</c>).</summary>
    [JsonPropertyName("session_id")]
    public string SessionId { get; set; } = "";

    /// <summary>yyyy-MM-dd по Израилю.</summary>
    [JsonPropertyName("date")]
    public string Date { get; set; } = "";

    [JsonPropertyName("start")]
    public string Start { get; set; } = "";

    [JsonPropertyName("end")]
    public string? End { get; set; }

    /// <summary>Занятие отменено тренером (Р9): ответить нельзя, ответы на месте.</summary>
    [JsonPropertyName("cancelled")]
    public bool Cancelled { get; set; }

    [JsonPropertyName("cancel_reason")]
    public string? CancelReason { get; set; }

    /// <summary>Название разовой тренировки (для шапки занятия); у занятия по расписанию — null.</summary>
    [JsonPropertyName("title")]
    public string? Title { get; set; }

    [JsonPropertyName("type")]
    public string? Type { get; set; }

    [JsonPropertyName("yes")]
    public int Yes { get; set; }

    [JsonPropertyName("maybe")]
    public int Maybe { get; set; }

    [JsonPropertyName("no")]
    public int No { get; set; }

    /// <summary>
    /// Знаменатель полосы: активные участники-аккаунты и активные пловцы группы без аккаунта
    /// (Р73), кроме тех, кто на перерыве и не ответил (Ш3.1 — «On break» не висит вечным «нет
    /// ответа»). Остаток — «нет ответа».
    /// </summary>
    [JsonPropertyName("total")]
    public int Total { get; set; }

    /// <summary>Ответ зрителя; null — не отвечал (или он не участник).</summary>
    [JsonPropertyName("mine")]
    public TrainingRsvpMineDto? Mine { get; set; }

    /// <summary>Зритель — активный участник: ему положены кнопки ответа.</summary>
    [JsonPropertyName("is_member")]
    public bool IsMember { get; set; }

    /// <summary>Зритель управляет группой: ему — список людей и ответ за участника.</summary>
    [JsonPropertyName("can_manage")]
    public bool CanManage { get; set; }

    /// <summary>Окно ответа для зрителя открыто (занятие не началось / управляющему — неделя после).</summary>
    [JsonPropertyName("can_answer")]
    public bool CanAnswer { get; set; }

    /// <summary>Зритель на перерыве в день занятия (Ш3.1): ответ «Going» его снимет.</summary>
    [JsonPropertyName("on_break")]
    public bool OnBreak { get; set; }

    /// <summary>Зритель «не тренируется с группой» (Р74): ответить может, статус ответ не снимает.</summary>
    [JsonPropertyName("not_training")]
    public bool NotTraining { get; set; }

    /// <summary>Последний день перерыва зрителя yyyy-MM-dd; null — бессрочно или не на перерыве.</summary>
    [JsonPropertyName("break_until")]
    public string? BreakUntil { get; set; }

    /// <summary>
    /// Вид по дорожкам (Ш3.2, вариант 3b): кто из идущих на какой дорожке. null — вида нет
    /// (выключен у группы, или «только план», а плана на дату нет).
    /// </summary>
    [JsonPropertyName("lane_view")]
    public TrainingLaneViewDto? LaneView { get; set; }

    /// <summary>
    /// Все активные участники с ответами — ТОЛЬКО управляющему (иначе null). Порядок: иду,
    /// не уверен, не приду, без ответа, на перерыве без ответа; внутри — по имени.
    /// </summary>
    [JsonPropertyName("people")]
    public List<TrainingRsvpPersonDto>? People { get; set; }

    /// <summary>
    /// Полоса «Needs you» рабочего стола тренера (CF4) — ТОЛЬКО управляющему. Считается из ответов,
    /// уровней, плана и заявок; своего списка «проблем» в данных нет.
    /// </summary>
    [JsonPropertyName("needs")]
    public TrainingNeedsDto? Needs { get; set; }

    /// <summary>
    /// Только в ответе PUT: ответ сдвинул пловца в плане дорожек даты (§5.3 плана
    /// trainings-coach-flow) — для тоста «… is going → lane 2» и Undo. null — плана нет или не сдвинул.
    /// </summary>
    [JsonPropertyName("lane_change")]
    public LaneChangeDto? LaneChange { get; set; }

    /// <summary>
    /// У занятия есть поток вида «заплывы» (этап 3 потоков): управляющему — по плану в любом статусе,
    /// участнику — по опубликованному. Включает переключатель «Racing / Not racing».
    /// </summary>
    [JsonPropertyName("has_races")]
    public bool HasRaces { get; set; }
}

/// <summary>Место пловца в плане дорожек: нет в плане («Not today»), Unassigned (lane_no null) или дорожка.</summary>
public sealed class LanePlaceDto
{
    [JsonPropertyName("in_plan")]
    public bool InPlan { get; set; }

    [JsonPropertyName("lane_no")]
    public int? LaneNo { get; set; }

    /// <summary>Место внутри корзины (0 — ведёт).</summary>
    [JsonPropertyName("order_no")]
    public int OrderNo { get; set; }

    [JsonPropertyName("pinned")]
    public bool Pinned { get; set; }

    /// <summary>Заплыв на дорожке (потоки занятия, этап 3); null — стоит списком.</summary>
    [JsonPropertyName("heat_no")]
    public int? HeatNo { get; set; }
}

/// <summary>Сдвиг одного пловца в плане дорожек: где был и где теперь.</summary>
public sealed class LaneChangeDto
{
    [JsonPropertyName("swimmer_id")]
    public int SwimmerId { get; set; }

    [JsonPropertyName("before")]
    public LanePlaceDto Before { get; set; } = new();

    [JsonPropertyName("after")]
    public LanePlaceDto After { get; set; } = new();
}

/// <summary>Что ждёт решения тренера на это занятие (CF4, полоса «Needs you»).</summary>
public sealed class TrainingNeedsDto
{
    /// <summary>Идущие («Going») пловцы без уровня.</summary>
    [JsonPropertyName("no_level")]
    public List<TrainingNeedPersonDto> NoLevel { get; set; } = [];

    /// <summary>Дорожки плана даты сверх «Max per lane».</summary>
    [JsonPropertyName("over_lanes")]
    public List<TrainingNeedLaneDto> OverLanes { get; set; } = [];

    /// <summary>Ожидающие заявки на вступление.</summary>
    [JsonPropertyName("requests")]
    public List<TrainingNeedPersonDto> Requests { get; set; } = [];

    /// <summary>Активные аккаунты, которых никто не связал с пловцом и тренер не сказал «Not a swimmer».</summary>
    [JsonPropertyName("unlinked")]
    public List<TrainingNeedPersonDto> Unlinked { get; set; } = [];
}

public sealed class TrainingNeedPersonDto
{
    [JsonPropertyName("user_id")]
    public int? UserId { get; set; }

    [JsonPropertyName("swimmer_id")]
    public int? SwimmerId { get; set; }

    [JsonPropertyName("name")]
    public string Name { get; set; } = "";

    /// <summary>
    /// Подсказка шторки «Who is this?»: пловец состава, которого человек отметил «Me», иначе
    /// совпадение по имени; null — подсказки нет.
    /// </summary>
    [JsonPropertyName("suggested_swimmer_id")]
    public int? SuggestedSwimmerId { get; set; }
}

public sealed class TrainingNeedLaneDto
{
    [JsonPropertyName("lane_no")]
    public int LaneNo { get; set; }

    [JsonPropertyName("count")]
    public int Count { get; set; }

    [JsonPropertyName("max")]
    public int Max { get; set; }
}

public sealed class TrainingRsvpMineDto
{
    [JsonPropertyName("answer")]
    public string Answer { get; set; } = "";

    [JsonPropertyName("note")]
    public string? Note { get; set; }

    /// <summary>Ответ поставил тренер, а не сам участник.</summary>
    [JsonPropertyName("set_by_coach")]
    public bool SetByCoach { get; set; }

    /// <summary>«Not racing»: идёт на занятие с заплывами, но в заплывах не участвует (этап 3 потоков).</summary>
    [JsonPropertyName("race_opt_out")]
    public bool RaceOptOut { get; set; }
}

/// <summary>
/// Человек в списке тренера: участник-аккаунт (<see cref="UserId"/>) или пловец группы без
/// аккаунта (<see cref="SwimmerId"/>, Р73) — ровно одно из двух.
/// </summary>
public sealed class TrainingRsvpPersonDto
{
    [JsonPropertyName("user_id")]
    public int? UserId { get; set; }

    /// <summary>Пловец группы (Р71), за которого отвечает тренер; null — это аккаунт.</summary>
    [JsonPropertyName("swimmer_id")]
    public int? SwimmerId { get; set; }

    /// <summary>Имя аккаунта (как в списке участников группы) или пловца группы (иврит по умолчанию).</summary>
    [JsonPropertyName("name")]
    public string Name { get; set; } = "";

    /// <summary>
    /// Имя без фамилии — подпись в ряду «кто идёт» шапки (решение Влада 08.12.2026). Аккаунт, который
    /// стоит пловцом, — имя пловца (иврит по умолчанию), иначе первое слово имени аккаунта.
    /// </summary>
    [JsonPropertyName("first_name")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? FirstName { get; set; }

    /// <summary>male | female | null — по привязанному пловцу, для цвета аватара.</summary>
    [JsonPropertyName("gender")]
    public string? Gender { get; set; }

    /// <summary>null — не ответил.</summary>
    [JsonPropertyName("answer")]
    public string? Answer { get; set; }

    [JsonPropertyName("note")]
    public string? Note { get; set; }

    [JsonPropertyName("set_by_coach")]
    public bool SetByCoach { get; set; }

    /// <summary>
    /// «Not racing»: отказался от заплывов занятия (этап 3 потоков) — метка в перекличке и на дорожке;
    /// «Auto-fill» его в клетку не ставит.
    /// </summary>
    [JsonPropertyName("race_opt_out")]
    public bool RaceOptOut { get; set; }

    /// <summary>На перерыве в день занятия (Ш3.1).</summary>
    [JsonPropertyName("on_break")]
    public bool OnBreak { get; set; }

    /// <summary>«Не тренируется с группой» (Р74): в знаменатель не входит, пока не ответит.</summary>
    [JsonPropertyName("not_training")]
    public bool NotTraining { get; set; }

    /// <summary>Сам вернулся с перерыва недавно — сколько дней был на нём («back after …»).</summary>
    [JsonPropertyName("back_after_days")]
    public int? BackAfterDays { get; set; }

    /// <summary>
    /// Пловец состава, которым человек стоит в группе: у аккаунта — по <c>HubGroupPersonResolver</c>,
    /// у пловца без аккаунта — он сам; null — аккаунт ни с кем не связан.
    /// </summary>
    [JsonPropertyName("linked_swimmer_id")]
    public int? LinkedSwimmerId { get; set; }

    /// <summary>Имя связанного пловца — строка «Account: linked to …» карточки (CF4).</summary>
    [JsonPropertyName("linked_swimmer_name")]
    public string? LinkedSwimmerName { get; set; }

    /// <summary>Уровень в группе: пловца, иначе аккаунта; null — нет.</summary>
    [JsonPropertyName("level_id")]
    public int? LevelId { get; set; }

    [JsonPropertyName("sub_level")]
    public int? SubLevel { get; set; }
}

/// <summary>
/// Вид по дорожкам на занятие (Ш3.2, <c>TrainingLaneView</c>). В бассейне — те, кто ответил
/// «иду» или «не уверен» (оба занимают место, «не уверен» рисуется пунктиром).
/// </summary>
public sealed class TrainingLaneViewDto
{
    /// <summary>
    /// plan — опубликованный план тренера на дату; auto — раскладка на лету по уровням
    /// (подпись «Auto · by level», не решение тренера); water — дорожек не знаем, одна общая «вода».
    /// </summary>
    [JsonPropertyName("source")]
    public string Source { get; set; } = "";

    [JsonPropertyName("lane_count")]
    public int LaneCount { get; set; }

    [JsonPropertyName("lanes")]
    public List<TrainingLaneDto> Lanes { get; set; } = [];

    /// <summary>Идущие без дорожки: план их не разложил / у них нет уровня, когда уровни в ходу.</summary>
    [JsonPropertyName("no_lane")]
    public List<TrainingLanePersonDto> NoLane { get; set; } = [];

    /// <summary>Имена других скрыты (у группы «Who's coming: coach only», зритель не тренер).</summary>
    [JsonPropertyName("names_hidden")]
    public bool NamesHidden { get; set; }

    /// <summary>
    /// Сетки заплывов опубликованного плана (потоки занятия, этап 3) — только потоки «заплывы», в
    /// которых занята хотя бы одна клетка; null — таких нет (занятие выглядит как без заплывов).
    /// Клетки — из ПЛАНА, а не из ответов: расстановку решил тренер.
    /// </summary>
    [JsonPropertyName("races")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<TrainingRaceDto>? Races { get; set; }
}

/// <summary>Сетка «заплыв × дорожка» одного потока «заплывы».</summary>
public sealed class TrainingRaceDto
{
    [JsonPropertyName("key")]
    public string Key { get; set; } = "";

    [JsonPropertyName("title")]
    public string? Title { get; set; }

    /// <summary>Сколько заплывов; последний — самый быстрый.</summary>
    [JsonPropertyName("heats")]
    public int Heats { get; set; }

    /// <summary>Дорожки потока в пределах плана, по возрастанию — столбцы сетки.</summary>
    [JsonPropertyName("lanes")]
    public List<int> Lanes { get; set; } = [];

    [JsonPropertyName("cells")]
    public List<TrainingRaceCellDto> Cells { get; set; } = [];
}

/// <summary>Занятая клетка сетки заплывов.</summary>
public sealed class TrainingRaceCellDto
{
    [JsonPropertyName("heat_no")]
    public int HeatNo { get; set; }

    [JsonPropertyName("lane_no")]
    public int LaneNo { get; set; }

    /// <summary>null — имя скрыто (у группы «Who is coming: coach only»), клетка просто занята.</summary>
    [JsonPropertyName("swimmer_id")]
    public int? SwimmerId { get; set; }

    /// <summary>Имя пловца (иврит по умолчанию); null — скрыто.</summary>
    [JsonPropertyName("name")]
    public string? Name { get; set; }

    /// <summary>Клетка зрителя — подсветка и строка «Heat 2 · Lane 6».</summary>
    [JsonPropertyName("is_me")]
    public bool IsMe { get; set; }
}

public sealed class TrainingLaneDto
{
    [JsonPropertyName("lane_no")]
    public int LaneNo { get; set; }

    /// <summary>Уровень дорожки — подпись «1 · fast»; null — без уровня.</summary>
    [JsonPropertyName("level")]
    public LanePlanLevelDto? Level { get; set; }

    /// <summary>Задание дорожки — только у плана (старое текстовое поле, до CF6).</summary>
    [JsonPropertyName("workout")]
    public string? Workout { get; set; }

    /// <summary>
    /// Workout занятия в версии уровня этой дорожки (CF6, §5.5 плана trainings-coach-flow) — только
    /// на дорожке, где стоит сам зритель (<c>is_me</c>): сеты его уровня и его времена. null — нет.
    /// Управляющему и участнику на ПРОШЕДШЕМ занятии (решение 26.11.2026) — на каждой дорожке.
    /// </summary>
    [JsonPropertyName("level_workout")]
    public WorkoutDto? LevelWorkout { get; set; }

    /// <summary>
    /// Поток дорожки у workout с потоками (01.12.2026: «заплывы» / «обычная тренировка») — приходит
    /// вместе с <see cref="LevelWorkout"/>; null — потоков нет или дорожка ни в одном.
    /// </summary>
    [JsonPropertyName("stream")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TrainingLaneStreamDto? Stream { get; set; }

    [JsonPropertyName("people")]
    public List<TrainingLanePersonDto> People { get; set; } = [];
}

/// <summary>Поток дорожки: ключ и название тренера.</summary>
public sealed class TrainingLaneStreamDto
{
    [JsonPropertyName("key")]
    public string Key { get; set; } = "";

    [JsonPropertyName("title")]
    public string? Title { get; set; }

    /// <summary><c>race</c> — поток «заплывы» (этап 3); null — обычный.</summary>
    [JsonPropertyName("kind")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Kind { get; set; }
}

public sealed class TrainingLanePersonDto
{
    /// <summary>Аккаунт; null — имя скрыто (кружок без имени).</summary>
    [JsonPropertyName("user_id")]
    public int? UserId { get; set; }

    /// <summary>Пловец, которым человек стоит на дорожке; null — стоит аккаунтом.</summary>
    [JsonPropertyName("swimmer_id")]
    public int? SwimmerId { get; set; }

    /// <summary>Имя пловца (иврит по умолчанию) или аккаунта; null — скрыто.</summary>
    [JsonPropertyName("name")]
    public string? Name { get; set; }

    /// <summary>
    /// Имя без фамилии — подпись плашки на дорожке (решение Влада 08.12.2026: «имена полностью, но
    /// без фамилий»). null — скрыто или неизвестно; тогда плашка показывает <see cref="Name"/>.
    /// </summary>
    [JsonPropertyName("first_name")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? FirstName { get; set; }

    /// <summary>male | female | null — цвет кружка.</summary>
    [JsonPropertyName("gender")]
    public string? Gender { get; set; }

    /// <summary>
    /// yes | maybe. Пусто — зритель на своей дорожке ПРОШЕДШЕГО занятия, на которое не отвечал
    /// (стоит по плану, решение 26.11.2026).
    /// </summary>
    [JsonPropertyName("answer")]
    public string Answer { get; set; } = "";

    [JsonPropertyName("note")]
    public string? Note { get; set; }

    /// <summary>Это зритель — кружок с кольцом.</summary>
    [JsonPropertyName("is_me")]
    public bool IsMe { get; set; }

    /// <summary>Сколько аккаунтов группы называют себя этим пловцом; 2+ — метка «2 claim».</summary>
    [JsonPropertyName("claims")]
    public int Claims { get; set; }
}

/// <summary>Ответ на занятие. <c>answer = null</c> — снять ответ.</summary>
public sealed class TrainingRsvpInputDto
{
    [JsonPropertyName("answer")]
    public string? Answer { get; set; }

    [JsonPropertyName("note")]
    public string? Note { get; set; }

    /// <summary>За кого отвечаем; null — за себя. Чужой — только управляющему.</summary>
    [JsonPropertyName("user_id")]
    public int? UserId { get; set; }

    /// <summary>
    /// Ответ за пловца группы без аккаунта (Р73) — только управляющему; вместе с
    /// <see cref="UserId"/> нельзя.
    /// </summary>
    [JsonPropertyName("swimmer_id")]
    public int? SwimmerId { get; set; }

    /// <summary>
    /// Undo тоста (CF4), только управляющему: вернуть пловца в плане дорожек на это место вместо
    /// правила «Going ставит на дорожку / Out снимает».
    /// </summary>
    [JsonPropertyName("restore_lane")]
    public LanePlaceDto? RestoreLane { get; set; }
}

/// <summary>
/// «Not racing» / «Race after all» (потоки занятия, этап 3) —
/// <c>PUT /api/hub-groups/{id}/rsvp/{session}/racing</c>. Субъект — как у ответа: без него — сам
/// зритель; чужой аккаунт или пловец без аккаунта — только управляющему.
/// </summary>
public sealed class TrainingRacingInputDto
{
    /// <summary>true — участвует в заплывах; false — «Not racing».</summary>
    [JsonPropertyName("racing")]
    public bool Racing { get; set; }

    [JsonPropertyName("user_id")]
    public int? UserId { get; set; }

    [JsonPropertyName("swimmer_id")]
    public int? SwimmerId { get; set; }
}

/// <summary>Отмена занятия (Р9): причина по желанию, до <c>TrainingRsvpRules.CancelReasonMax</c> символов.</summary>
public sealed class TrainingCancelInputDto
{
    [JsonPropertyName("reason")]
    public string? Reason { get; set; }
}

/// <summary>Итог записи ответа: либо новые ответы занятия, либо код отказа.</summary>
public sealed class TrainingRsvpSaveResult
{
    public TrainingRsvpDto? Rsvp { get; init; }

    /// <summary>null — успех; иначе текст для 400/403/404.</summary>
    public string? Error { get; init; }

    /// <summary>HTTP-код отказа (400 / 403 / 404); у успеха не используется.</summary>
    public int Status { get; init; }

    public static TrainingRsvpSaveResult Ok(TrainingRsvpDto dto) => new() { Rsvp = dto };
    public static TrainingRsvpSaveResult Fail(int status, string error) => new() { Status = status, Error = error };
}

/// <summary>
/// Прошедшее занятие в списке «Past» тренера (CF9, docs/plans/trainings-coach-flow-plan.md) —
/// <c>GET /api/hub-groups/{id}/past-trainings</c>. Только управляющему, без кэша. Занятие — та же
/// форма, что у ближайших (его <c>id</c> открывает ответы), плюс сколько ответило: знаменателя нет —
/// состав группы с тех пор мог поменяться.
///
/// Участнику (решение Влада 26.11.2026) — тот же список, но только занятия с опубликованным планом и
/// БЕЗ счётчиков: <c>yes / maybe / no</c> в ответе нет (null).
/// </summary>
public sealed class PastTrainingDto
{
    [JsonPropertyName("session")]
    public NextTrainingDto Session { get; set; } = new();

    [JsonPropertyName("yes")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Yes { get; set; }

    [JsonPropertyName("maybe")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Maybe { get; set; }

    [JsonPropertyName("no")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? No { get; set; }
}
