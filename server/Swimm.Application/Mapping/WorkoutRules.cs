using System.Text.Json;
using Swimm.Application.Dtos;

namespace Swimm.Application.Mapping;

/// <summary>
/// Правила workout занятия (docs/plans/trainings-coach-flow-plan.md, §5.5, CF6) — без БД: границы
/// документа, приведение к чистому виду, хранение строкой JSON и «версия уровня» для участника.
/// Что id уровней принадлежат группе — проверяет сервис. Ошибки — видимый UI, по-английски.
/// Итоговые метры здесь не считаются (решение: считает клиент, сервер их не хранит).
/// </summary>
public static class WorkoutRules
{
    public const int MaxSets = 30;
    public const int MaxLinesPerSet = 40;
    public const int MaxRepeat = 20;
    public const int MaxReps = 99;
    public const int MaxDistance = 10000;
    public const int NoteMaxLength = 1000;
    public const int TitleMaxLength = 200;
    public const int TextMaxLength = 500;
    public const int IntensityMaxLength = 12;
    public const int SendOffMaxLength = 24;
    /// <summary>Подпись повторов для печати (<see cref="WorkoutLineDto.RepsPrint"/>): «2-3», «10 - 12».</summary>
    public const int RepsPrintMaxLength = 12;
    public const int MaxStreams = 6;
    public const int StreamKeyMaxLength = 24;
    /// <summary>Заплывов у потока «заплывы» — не больше (зеркало CHECK <c>CK_LanePlanSwimmers_HeatNo</c>).</summary>
    public const int MaxHeats = 20;

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    /// <summary>
    /// Проверить и привести к чистому виду: обрезать пробелы, пустое — null, пустые ячейки уровней
    /// выбросить. Пустой документ (ни заметки, ни сетов, ни потоков) — null: workout стёрт.
    /// </summary>
    public static (WorkoutDto? Workout, string? Error) Normalize(WorkoutDto? input)
    {
        if (input == null) return (null, null);

        var note = Clean(input.Note);
        if (note?.Length > NoteMaxLength) return (null, $"Workout note is longer than {NoteMaxLength} characters.");

        var sets = input.Sets ?? [];
        if (sets.Count > MaxSets) return (null, $"A workout has at most {MaxSets} sets.");

        var (streams, streamError) = NormalizeStreams(input.Streams);
        if (streamError != null) return (null, streamError);

        var result = new WorkoutDto { Note = note, Streams = streams };
        for (var i = 0; i < sets.Count; i++)
        {
            var set = sets[i];
            var label = $"Set {i + 1}";
            var title = Clean(set.Title);
            if (title?.Length > TitleMaxLength) return (null, $"{label}: the title is longer than {TitleMaxLength} characters.");
            if (set.Repeat is < 1 or > MaxRepeat) return (null, $"{label}: repeat from 1 to {MaxRepeat}.");

            var lines = set.Lines ?? [];
            if (lines.Count > MaxLinesPerSet) return (null, $"{label}: at most {MaxLinesPerSet} lines.");

            var clean = new WorkoutSetDto
            {
                Title = title,
                Repeat = set.Repeat,
                // Пустой список галочек — «никому»: так не бывает осмысленно, но хранится как есть.
                LevelIds = set.LevelIds?.Distinct().ToList(),
                Main = set.Main,
                Stream = Clean(set.Stream),
            };
            if (clean.Stream != null && streams?.Any(s => s.Key == clean.Stream) != true)
                return (null, $"{label}: unknown stream \"{clean.Stream}\".");
            // «Timed» (этап 4) — только у сета потока «заплывы»: старты вводятся в его сетке. У сета
            // другого потока галочка молча снимается (тренер сменил поток сета или вид потока).
            clean.Timed = set.Timed
                          && streams?.Any(s => s.Key == clean.Stream && s.Kind == WorkoutStreamKind.Race) == true;
            foreach (var line in lines)
            {
                var (cleanLine, error) = NormalizeLine(line, label);
                if (cleanLine == null) return (null, error);
                clean.Lines.Add(cleanLine);
            }
            result.Sets.Add(clean);
        }

        // Потоки без сетов — не пустой документ (этап 3): поток «заплывы» значим и сам по себе — по нему
        // стоит сетка заплывов в плане дорожек, а сеты тренер может дописать позже.
        return result.Note == null && result.Sets.Count == 0 && result.Streams == null ? (null, null) : (result, null);
    }

    /// <summary>
    /// Потоки: ключи непустые и разные, дорожка — не более чем в одном потоке. Пустой список — null
    /// (потоков нет). Что номера дорожек не больше числа дорожек плана, не проверяем: план меняют
    /// отдельным запросом, а лишний номер просто не встретится.
    /// </summary>
    private static (List<WorkoutStreamDto>? Streams, string? Error) NormalizeStreams(List<WorkoutStreamDto>? input)
    {
        if (input == null || input.Count == 0) return (null, null);
        if (input.Count > MaxStreams) return (null, $"A workout has at most {MaxStreams} streams.");

        var result = new List<WorkoutStreamDto>();
        var taken = new HashSet<int>();
        foreach (var stream in input)
        {
            var key = Clean(stream.Key);
            if (key == null) return (null, "A stream needs a key.");
            if (key.Length > StreamKeyMaxLength) return (null, $"A stream key is longer than {StreamKeyMaxLength} characters.");
            if (result.Any(s => s.Key == key)) return (null, $"Stream \"{key}\" is listed twice.");
            var title = Clean(stream.Title);
            if (title?.Length > TitleMaxLength) return (null, $"Stream \"{key}\": the title is longer than {TitleMaxLength} characters.");

            var lanes = (stream.Lanes ?? []).Distinct().OrderBy(n => n).ToList();
            if (lanes.Any(n => n < 1 || n > LanePlanRules.MaxLanes))
                return (null, $"Stream \"{key}\": lanes from 1 to {LanePlanRules.MaxLanes}.");
            foreach (var no in lanes)
                if (!taken.Add(no)) return (null, $"Lane {no} is in two streams.");
            // Вид потока (этап 3): «заплывы» требует числа заплывов; у обычного потока оно не хранится.
            var kind = Clean(stream.Kind);
            if (kind != null && kind != WorkoutStreamKind.Race)
                return (null, $"Stream \"{key}\": unknown kind \"{kind}\".");
            if (kind == WorkoutStreamKind.Race && stream.Heats is not (>= 1 and <= MaxHeats))
                return (null, $"Stream \"{key}\": heats from 1 to {MaxHeats}.");

            result.Add(new WorkoutStreamDto
            {
                Key = key, Title = title, Lanes = lanes, Kind = kind,
                Heats = kind == WorkoutStreamKind.Race ? stream.Heats : null,
            });
        }
        return (result, null);
    }

    /// <summary>Поток дорожки; null — потоков нет или дорожка ни в одном (плывёт только сеты «всем потокам»).</summary>
    public static WorkoutStreamDto? StreamOfLane(WorkoutDto? workout, int laneNo) =>
        workout?.Streams?.FirstOrDefault(s => s.Lanes.Contains(laneNo));

    /// <summary>Потоки вида «заплывы» (этап 3), в порядке документа.</summary>
    public static IReadOnlyList<WorkoutStreamDto> RaceStreams(WorkoutDto? workout) =>
        workout?.Streams?.Where(s => s.Kind == WorkoutStreamKind.Race).ToList() ?? [];

    /// <summary>
    /// У плана есть заплывы: хотя бы одна дорожка потока «заплывы» лежит в пределах его дорожек. Поток,
    /// все дорожки которого убраны уменьшением числа дорожек, заплывов не даёт — как у сетки и у
    /// постановки по ответу.
    /// </summary>
    public static bool HasRaces(WorkoutDto? workout, int laneCount) =>
        RaceStreams(workout).Any(s => s.Lanes.Any(no => no >= 1 && no <= laneCount));

    /// <summary>Дорожка принадлежит потоку «заплывы»: люди на ней стоят клетками, а не списком.</summary>
    public static bool IsRaceLane(WorkoutDto? workout, int laneNo) =>
        StreamOfLane(workout, laneNo)?.Kind == WorkoutStreamKind.Race;

    /// <summary>
    /// Заплыв, который действует: дорожка — потока «заплывы», номер — в пределах его числа заплывов.
    /// Иначе null — пловец стоит на дорожке списком. Проверка стоит на чтении, а не отказом при записи
    /// плана: workout и план сохраняются двумя независимыми запросами, и клетка могла прийти раньше
    /// потока (или поток уже сократили).
    /// </summary>
    public static int? EffectiveHeat(WorkoutDto? workout, int? laneNo, int? heatNo)
    {
        if (laneNo is not int lane || heatNo is not int heat) return null;
        var stream = StreamOfLane(workout, lane);
        return stream?.Kind == WorkoutStreamKind.Race && heat >= 1 && heat <= (stream.Heats ?? 0) ? heat : null;
    }

    private static (WorkoutLineDto? Line, string? Error) NormalizeLine(WorkoutLineDto line, string label)
    {
        if (line.Reps is < 1 or > MaxReps) return (null, $"{label}: reps from 1 to {MaxReps}.");
        if (line.Distance is < 0 or > MaxDistance) return (null, $"{label}: distance from 0 to {MaxDistance} m.");

        var text = Clean(line.Text);
        if (text?.Length > TextMaxLength) return (null, $"{label}: a line is longer than {TextMaxLength} characters.");
        var intensity = Clean(line.Intensity);
        if (intensity?.Length > IntensityMaxLength) return (null, $"{label}: intensity is longer than {IntensityMaxLength} characters.");
        // Подпись повторов для печати — диапазон тренера без скобок: цифры, пробел, дефис или тире.
        var repsPrint = Clean(line.RepsPrint);
        if (repsPrint?.Length > RepsPrintMaxLength) return (null, $"{label}: \"print as\" is longer than {RepsPrintMaxLength} characters.");
        if (repsPrint != null && !repsPrint.All(IsRepsPrintChar))
            return (null, $"{label}: \"print as\" takes only digits, spaces and a dash.");

        Dictionary<int, WorkoutCellDto>? perLevel = null;
        foreach (var (levelId, cell) in line.PerLevel ?? [])
        {
            if (cell == null) continue;
            var sendOff = Clean(cell.SendOff);
            if (sendOff?.Length > SendOffMaxLength) return (null, $"{label}: a send-off is longer than {SendOffMaxLength} characters.");
            if (cell.Reps is < 1 or > MaxReps) return (null, $"{label}: reps from 1 to {MaxReps}.");
            if (sendOff == null && cell.Reps == null) continue;
            perLevel ??= [];
            perLevel[levelId] = new WorkoutCellDto { SendOff = sendOff, Reps = cell.Reps };
        }

        return (new WorkoutLineDto
        {
            Reps = line.Reps,
            RepsPrint = repsPrint,
            Distance = line.Distance == 0 ? null : line.Distance,
            Text = text,
            Intensity = intensity,
            PerLevel = perLevel,
        }, null);
    }

    /// <summary>Все id уровней, которые документ называет (галочки сетов и ключи ячеек).</summary>
    public static IReadOnlySet<int> LevelIdsUsed(WorkoutDto workout) =>
        workout.Sets.SelectMany(s => (s.LevelIds ?? []).Concat(s.Lines.SelectMany(l => l.PerLevel?.Keys ?? Enumerable.Empty<int>())))
            .ToHashSet();

    public static string Serialize(WorkoutDto workout) => JsonSerializer.Serialize(workout, Json);

    /// <summary>Хранимая строка → документ; битая или пустая — null (план без workout).</summary>
    public static WorkoutDto? Parse(string? stored)
    {
        if (string.IsNullOrWhiteSpace(stored)) return null;
        try
        {
            return JsonSerializer.Deserialize<WorkoutDto>(stored, Json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Версия уровня — то, что получает участник (§5.5: «сервер отдаёт только версию уровня его
    /// дорожки»): сеты, отмеченные для этого уровня (или для всех), в ячейках — только его время.
    /// <paramref name="levelId"/> null (дорожка без уровня) — только сеты для всех, без времён.
    /// Ничего не осталось — null.
    /// <para>
    /// <paramref name="laneNo"/> — дорожка, для которой версия: у workout с потоками остаются сеты её
    /// потока и сеты «всем потокам»; уровень отбирает внутри потока. null — потоки не учитываются.
    /// В версии потоков уже нет (<c>streams</c> и <c>stream</c> сняты): клиент считает её метры как
    /// обычный workout.
    /// </para>
    /// </summary>
    public static WorkoutDto? ForLevel(WorkoutDto? workout, int? levelId, int? laneNo = null)
    {
        if (workout == null) return null;

        var byStream = laneNo != null && workout.Streams is { Count: > 0 };
        var laneStream = byStream ? StreamOfLane(workout, laneNo!.Value)?.Key : null;

        // Сет без названия получает «Set N» по общему номеру (SetNumbers), посчитанному ДО отсева:
        // параллельные сеты разных уровней делят номер, а уровень, который пропускает сет 2, видит
        // дальше «Set 3», а не «Set 2» — номер совпадает у всех дорожек и с тем, что говорит тренер.
        var numbers = SetNumbers(workout.Sets);
        var sets = workout.Sets
            .Select((s, i) => (Set: s, No: numbers[i]))
            .Where(x => !byStream || x.Set.Stream == null || x.Set.Stream == laneStream)
            .Where(x => x.Set.LevelIds == null || (levelId is int id && x.Set.LevelIds.Contains(id)))
            .Select(x => new WorkoutSetDto
            {
                Title = x.Set.Title ?? $"Set {x.No}",
                Repeat = x.Set.Repeat,
                LevelIds = null,
                Main = x.Set.Main,
                Lines = x.Set.Lines.Select(l => new WorkoutLineDto
                {
                    Reps = l.Reps,
                    // Подпись для печати — общая у строки: своё число повторов уровня её не отменяет.
                    RepsPrint = l.RepsPrint,
                    Distance = l.Distance,
                    Text = l.Text,
                    Intensity = l.Intensity,
                    PerLevel = levelId is int lid && l.PerLevel != null && l.PerLevel.TryGetValue(lid, out var cell)
                        ? new Dictionary<int, WorkoutCellDto> { [lid] = new() { SendOff = cell.SendOff, Reps = cell.Reps } }
                        : null,
                }).ToList(),
            })
            .ToList();

        return sets.Count == 0 && workout.Note == null ? null : new WorkoutDto { Note = workout.Note, Sets = sets };
    }

    /// <summary>
    /// Номера сетов «по параллельным блокам» (решение Влада, 08.12.2026: «мы плаваем параллельно,
    /// сеты должны совпадать»). Тренер пишет лист колонками по уровням: разминка 400 у сильных, 300 у
    /// средних, 200 у слабых — это один сет занятия. Номер сета — на единицу больше номера последнего
    /// сета выше по списку, который плывёт та же дорожка (не параллельного ему); таких нет — 1. Сет
    /// «для всех» ни с кем не параллелен. У одной дорожки номера растут и не повторяются; общая
    /// тренировка, где уровень пропускает сет 2, нумеруется как раньше: 1, 3. Зеркало клиентского
    /// <c>workoutSetNumbers</c> (workout-set-numbers.ts).
    /// </summary>
    public static IReadOnlyList<int> SetNumbers(IReadOnlyList<WorkoutSetDto> sets)
    {
        var numbers = new int[sets.Count];
        for (var i = 0; i < sets.Count; i++)
        {
            var before = 0;
            for (var j = 0; j < i; j++)
                if (numbers[j] > before && !AreParallel(sets[j], sets[i])) before = numbers[j];
            numbers[i] = before + 1;
        }
        return numbers;
    }

    /// <summary>Ни одна дорожка не плывёт оба сета: разные потоки или непересекающиеся уровни.</summary>
    private static bool AreParallel(WorkoutSetDto a, WorkoutSetDto b)
    {
        if (a.Stream != null && b.Stream != null && a.Stream != b.Stream) return true;
        return a.LevelIds != null && b.LevelIds != null && !a.LevelIds.Intersect(b.LevelIds).Any();
    }

    /// <summary>Знак подписи повторов для печати: ASCII-цифра, пробел, дефис «-» или тире «–».</summary>
    private static bool IsRepsPrintChar(char c) => c is (>= '0' and <= '9') or ' ' or '-' or '–';

    private static string? Clean(string? value)
    {
        var trimmed = value?.Trim();
        return string.IsNullOrEmpty(trimmed) ? null : trimmed;
    }
}
