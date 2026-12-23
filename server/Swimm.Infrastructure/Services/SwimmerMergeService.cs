using Microsoft.EntityFrameworkCore;
using Swimm.Application.Abstractions;
using Swimm.Application.Dtos;
using Swimm.Application.Mapping;
using Swimm.Domain.Entities;
using Swimm.Infrastructure.Data;

namespace Swimm.Infrastructure.Services;

/// <summary>
/// Склейка пловцов-дублей. Перевешивает на канонического: Results, Sys_UserFavorites,
/// HubGroupMembers, Sys_HubGroupUserMembers, Sys_UserMedia, Sys_HubGroupMedia,
/// Sys_TrainingResults, Sys_HubGroupSwimmerLevels, Sys_HubGroupBreaks, Sys_LanePlanSwimmers, Sys_LanePlanEvents,
/// Sys_SwimmerClubChanges, RecordVerifications.SwimmerId, Sys_AppUsers.SwimmerId (кандидат смены клуба дубля — удаляется);
/// пустые поля канонического дозаполняет
/// из дубля (и привязку к loglig — <see cref="MoveLoglig"/>); дубль удаляет. Конфликты (общий заплыв, membership/favorite уже есть у
/// канонического — последние решаются удалением строки дубля) — см. по месту.
/// Все изменения — одним SaveChanges (одна транзакция); dry-run не пишет ничего.
/// </summary>
public class SwimmerMergeService(SwimmDbContext db) : ISwimmerMergeService
{
    public async Task<SwimmerMergeReport> MergeAsync(
        IReadOnlyList<SwimmerMergePair> pairs, bool dryRun = true, CancellationToken ct = default)
    {
        // A2: пересекающиеся пары (один и тот же Id в нескольких парах, в любой роли) —
        // ошибка ввода, отклоняем весь вызов до любых обращений к БД. Self-пары (canonical
        // == duplicate) в этот подсчёт не включаем — для них остаётся отдельный per-pair error.
        var idCounts = new Dictionary<int, int>();
        foreach (var pair in pairs)
        {
            if (pair.CanonicalId == pair.DuplicateId) continue;
            idCounts[pair.CanonicalId] = idCounts.GetValueOrDefault(pair.CanonicalId) + 1;
            idCounts[pair.DuplicateId] = idCounts.GetValueOrDefault(pair.DuplicateId) + 1;
        }
        var overlapping = idCounts.Where(kv => kv.Value > 1).Select(kv => kv.Key).ToList();
        if (overlapping.Count > 0)
        {
            throw new ArgumentException(
                $"Пересекающиеся пары: один и тот же пловец участвует в нескольких парах (Id: {string.Join(", ", overlapping)}). Разбейте на отдельные вызовы.");
        }

        var report = new SwimmerMergeReport { DryRun = dryRun };

        foreach (var pair in pairs)
        {
            var res = new SwimmerMergePairResult { CanonicalId = pair.CanonicalId, DuplicateId = pair.DuplicateId };
            report.Pairs.Add(res);

            if (pair.CanonicalId == pair.DuplicateId)
            {
                res.Status = "error";
                res.Conflicts.Add("canonical и duplicate совпадают");
                continue;
            }

            var canonical = await db.Swimmers.FirstOrDefaultAsync(s => s.Id == pair.CanonicalId, ct);
            var duplicate = await db.Swimmers.FirstOrDefaultAsync(s => s.Id == pair.DuplicateId, ct);
            if (canonical is null || duplicate is null)
            {
                res.Status = "error";
                res.Conflicts.Add($"пловец не найден: {(canonical is null ? pair.CanonicalId : pair.DuplicateId)}");
                continue;
            }
            if (IsSynthetic(canonical) || IsSynthetic(duplicate))
            {
                res.Status = "error";
                res.Conflicts.Add("синтетические пловцы (SYNTH-) не мержатся");
                continue;
            }

            // Общий заплыв: у обоих есть индивидуальный результат одного (соревнование,
            // стиль, дистанция) — это разные люди либо грязные данные; не мержим.
            var canonKeys = await db.Results.AsNoTracking()
                .Where(r => r.SwimmerId == canonical.Id && r.RelayId == null)
                .Select(r => new { r.CompetitionId, r.StyleId, r.Distance })
                .ToListAsync(ct);
            var dupKeys = await db.Results.AsNoTracking()
                .Where(r => r.SwimmerId == duplicate.Id && r.RelayId == null)
                .Select(r => new { r.CompetitionId, r.StyleId, r.Distance })
                .ToListAsync(ct);
            var shared = canonKeys.Intersect(dupKeys).ToList();
            if (shared.Count > 0)
            {
                res.Status = "conflict";
                res.Conflicts.AddRange(shared.Select(k =>
                    $"общий заплыв: competition {k.CompetitionId}, style {k.StyleId}, {k.Distance}"));
                continue;
            }

            // Две живые привязки к loglig — два разных профиля: кто из них этот человек, решает
            // админ (как «общий заплыв»). Rejected — не привязка, а метка «не он»: она не мешает.
            if (IsLiveLoglig(canonical) && IsLiveLoglig(duplicate) && canonical.LogligId != duplicate.LogligId)
            {
                res.Status = "conflict";
                res.Conflicts.Add($"у обоих привязка loglig: canonical {canonical.LogligId}, duplicate {duplicate.LogligId}");
                continue;
            }

            // Разные полные даты рождения — два человека (Р147); опечатку в одной части даты решает тот, кто
            // выбрал пару. Самих дат в отчёт не пишем.
            if (canonical.FullBirthDate is { } canonBirth && duplicate.FullBirthDate is { } dupBirth
                && Swimm.Application.Mapping.BirthDateRule.DifferentPeople(canonBirth, dupBirth, sameClub: true))
            {
                res.Status = "conflict";
                res.Conflicts.Add("полные даты рождения из протоколов разные — это тёзки");
                continue;
            }

            // --- Перенос связей (tracked-сущности: InMemory-совместимо, объёмы небольшие) ---

            var results = await db.Results.Where(r => r.SwimmerId == duplicate.Id).ToListAsync(ct);
            foreach (var r in results) r.SwimmerId = canonical.Id;
            Note(res, "Results", results.Count);

            // Ноги эстафет: FK RelayMember→Swimmer = Restrict, уникальный (RelayId, SwimmerId).
            // Без переноса удаление дубля падает DbUpdateException. Если канонический уже нога
            // той же эстафеты (обычно дефект данных — один человек дважды) — строку дубля удаляем.
            var relayLegs = await db.RelayMembers.Where(m => m.SwimmerId == duplicate.Id).ToListAsync(ct);
            var canonRelays = await db.RelayMembers
                .Where(m => m.SwimmerId == canonical.Id).Select(m => m.RelayId).ToListAsync(ct);
            foreach (var leg in relayLegs)
            {
                if (canonRelays.Contains(leg.RelayId))
                {
                    db.RelayMembers.Remove(leg);
                    res.Actions.Add($"RelayMembers: нога эстафеты {leg.RelayId} удалена (canonical уже в составе)");
                }
                else leg.SwimmerId = canonical.Id;
            }
            Note(res, "RelayMembers", relayLegs.Count);

            // Favorites: у пользователя может быть избранным и канонический — тогда строку дубля удаляем.
            var favs = await db.UserFavorites.Where(f => f.SwimmerId == duplicate.Id).ToListAsync(ct);
            var favUsersOfCanonical = await db.UserFavorites
                .Where(f => f.SwimmerId == canonical.Id).Select(f => f.UserId).ToListAsync(ct);
            foreach (var f in favs)
            {
                if (favUsersOfCanonical.Contains(f.UserId))
                {
                    db.UserFavorites.Remove(f);
                    res.Actions.Add($"Sys_UserFavorites: строка user {f.UserId} удалена (canonical уже в избранном)");
                }
                else f.SwimmerId = canonical.Id;
            }
            Note(res, "Sys_UserFavorites", favs.Count);

            // Членства в группах: уникальный (HubGroupId, SwimmerId) — дубль-строку удаляем, а
            // каноническая берёт итог обеих по правилу HubGroupClubRules.MergeRows: ручная
            // побеждает клубную (и тогда видима), две клубные — скрыта, если скрыта хоть одна.
            var members = await db.HubGroupMembers.Where(m => m.SwimmerId == duplicate.Id).ToListAsync(ct);
            var canonRows = await db.HubGroupMembers
                .Where(m => m.SwimmerId == canonical.Id).ToDictionaryAsync(m => m.HubGroupId, ct);
            foreach (var m in members)
            {
                if (canonRows.TryGetValue(m.HubGroupId, out var canonRow))
                {
                    var (source, excluded) = HubGroupClubRules.MergeRows(
                        (canonRow.Source, canonRow.IsExcluded), (m.Source, m.IsExcluded));
                    // Роль — от строки, которую владелец завёл руками: у клубной она всегда member.
                    if (m.Source == HubGroupMemberSource.Manual && canonRow.Source != HubGroupMemberSource.Manual)
                        canonRow.Role = m.Role;
                    canonRow.Source = source;
                    canonRow.IsExcluded = excluded;

                    db.HubGroupMembers.Remove(m);
                    res.Actions.Add($"HubGroupMembers: строка группы {m.HubGroupId} удалена (canonical уже в группе)");
                }
                else m.SwimmerId = canonical.Id;
            }
            Note(res, "HubGroupMembers", members.Count);

            var userMembers = await db.HubGroupUserMembers.Where(m => m.SwimmerId == duplicate.Id).ToListAsync(ct);
            foreach (var m in userMembers) m.SwimmerId = canonical.Id;
            Note(res, "Sys_HubGroupUserMembers", userMembers.Count);

            var userMedia = await db.UserMedia.Where(m => m.SwimmerId == duplicate.Id).ToListAsync(ct);
            foreach (var m in userMedia) m.SwimmerId = canonical.Id;
            Note(res, "Sys_UserMedia", userMedia.Count);

            var groupMedia = await db.HubGroupMedia.Where(m => m.SwimmerId == duplicate.Id).ToListAsync(ct);
            foreach (var m in groupMedia) m.SwimmerId = canonical.Id;
            Note(res, "Sys_HubGroupMedia", groupMedia.Count);

            // Один повтор пловца — одна строка (UQ_TrainingResults_Repeat, этап 4 потоков): у канонического
            // уже есть время на том же «сессия + сет + порядок» — его строка главнее, строка дубля уходит.
            var trainings = await db.TrainingResults.Where(t => t.SwimmerId == duplicate.Id).ToListAsync(ct);
            var canonRepeats = (await db.TrainingResults
                .Where(t => t.SwimmerId == canonical.Id)
                .Select(t => new { t.SessionId, t.SetNo, t.OrderNo }).ToListAsync(ct))
                .Select(t => (t.SessionId, t.SetNo, t.OrderNo)).ToHashSet();
            foreach (var t in trainings)
            {
                if (canonRepeats.Contains((t.SessionId, t.SetNo, t.OrderNo)))
                {
                    db.TrainingResults.Remove(t);
                    res.Actions.Add($"Sys_TrainingResults: повтор {t.SetNo}.{t.OrderNo} сессии {t.SessionId} удалён (у canonical свой)");
                }
                else t.SwimmerId = canonical.Id;
            }
            Note(res, "Sys_TrainingResults", trainings.Count);

            // Заявки стартового протокола: FK Restrict — без переноса удаление дубля падало
            // (08.10.2026, И-49: тень с привязкой к loglig уже набрала заявки). Уникальный ключ —
            // заплыв × дорожка × пловец: у канонического та же клетка — его строка главнее.
            var dupEntries = await db.CompetitionEntries.Where(e => e.SwimmerId == duplicate.Id).ToListAsync(ct);
            var canonSlots = (await db.CompetitionEntries
                .Where(e => e.SwimmerId == canonical.Id)
                .Select(e => new { e.OrgDisciplineId, e.Heat, e.Lane }).ToListAsync(ct))
                .Select(s => (s.OrgDisciplineId, s.Heat, s.Lane)).ToHashSet();
            foreach (var e in dupEntries)
            {
                if (canonSlots.Contains((e.OrgDisciplineId, e.Heat, e.Lane)))
                {
                    db.CompetitionEntries.Remove(e);
                    res.Actions.Add($"CompetitionEntries: заявка {e.Id} удалена (canonical уже в той же клетке)");
                }
                else e.SwimmerId = canonical.Id;
            }
            Note(res, "CompetitionEntries", dupEntries.Count);

            // Ответы «иду / не приду» за пловца группы (Ш2): FK каскад — без переноса удаление дубля
            // МОЛЧА уносило ответы. Один ответ на занятие (частичный UNIQUE) — у канонического уже
            // есть ответ на то же занятие — главнее его.
            var dupRsvps = await db.HubGroupTrainingRsvps.Where(r => r.SwimmerId == duplicate.Id).ToListAsync(ct);
            var canonSessions = (await db.HubGroupTrainingRsvps
                .Where(r => r.SwimmerId == canonical.Id)
                .Select(r => new { r.HubGroupId, r.SessionDate, r.SessionStart }).ToListAsync(ct))
                .Select(s => (s.HubGroupId, s.SessionDate, s.SessionStart)).ToHashSet();
            foreach (var r in dupRsvps)
            {
                if (canonSessions.Contains((r.HubGroupId, r.SessionDate, r.SessionStart)))
                {
                    db.HubGroupTrainingRsvps.Remove(r);
                    res.Actions.Add($"Sys_HubGroupTrainingRsvps: ответ на занятие {r.SessionDate} {r.SessionStart} удалён (у canonical свой)");
                }
                else r.SwimmerId = canonical.Id;
            }
            Note(res, "Sys_HubGroupTrainingRsvps", dupRsvps.Count);

            // Уровни и планы дорожек (docs/plans/lane-plans-plan.md): SwimmerId — часть первичного
            // ключа, править его на месте EF не даёт, поэтому строка дубля пересоздаётся на
            // канонического. У их FK каскад: без переноса удаление дубля молча унесло бы уровень
            // и места в планах. Канонический уже есть в той же группе/плане — его строка главнее.
            var dupLevels = await db.HubGroupSwimmerLevels.Where(l => l.SwimmerId == duplicate.Id).ToListAsync(ct);
            var canonLevelGroups = await db.HubGroupSwimmerLevels
                .Where(l => l.SwimmerId == canonical.Id).Select(l => l.HubGroupId).ToListAsync(ct);
            foreach (var l in dupLevels)
            {
                db.HubGroupSwimmerLevels.Remove(l);
                if (canonLevelGroups.Contains(l.HubGroupId))
                {
                    res.Actions.Add($"Sys_HubGroupSwimmerLevels: уровень в группе {l.HubGroupId} — остался канонического");
                    continue;
                }
                db.HubGroupSwimmerLevels.Add(new HubGroupSwimmerLevel
                {
                    HubGroupId = l.HubGroupId, SwimmerId = canonical.Id, LevelId = l.LevelId, SubLevel = l.SubLevel,
                });
            }
            Note(res, "Sys_HubGroupSwimmerLevels", dupLevels.Count);

            // «On break» пловца (Ш3.1) — тоже каскад по пловцу: переносим на канонического вместе с
            // историей. Открытый перерыв у канонического в той же группе уже есть — открытый дубля
            // закрываем: открытый у субъекта один (частичный UNIQUE).
            var dupBreaks = await db.HubGroupBreaks.Where(b => b.SwimmerId == duplicate.Id).ToListAsync(ct);
            var canonOpenGroups = await db.HubGroupBreaks
                .Where(b => b.SwimmerId == canonical.Id && b.EndedAt == null)
                .Select(b => b.HubGroupId).ToListAsync(ct);
            foreach (var b in dupBreaks)
            {
                if (b.EndedAt == null && canonOpenGroups.Contains(b.HubGroupId)) b.EndedAt = DateTime.UtcNow;
                b.SwimmerId = canonical.Id;
            }
            Note(res, "Sys_HubGroupBreaks", dupBreaks.Count);

            var dupPlaces = await db.LanePlanSwimmers.Where(p => p.SwimmerId == duplicate.Id).ToListAsync(ct);
            var canonPlans = await db.LanePlanSwimmers
                .Where(p => p.SwimmerId == canonical.Id).Select(p => p.PlanId).ToListAsync(ct);
            foreach (var p in dupPlaces)
            {
                db.LanePlanSwimmers.Remove(p);
                if (canonPlans.Contains(p.PlanId))
                {
                    res.Actions.Add($"Sys_LanePlanSwimmers: место в плане {p.PlanId} — осталось канонического");
                    continue;
                }
                db.LanePlanSwimmers.Add(new LanePlanSwimmer
                {
                    PlanId = p.PlanId, SwimmerId = canonical.Id, LaneNo = p.LaneNo, OrderNo = p.OrderNo,
                    // Клетка заплыва переезжает с местом (уникальность клетки отложенная — удаление
                    // дубля и вставка канонического в одном сохранении её не нарушают).
                    HeatNo = p.HeatNo,
                });
            }
            Note(res, "Sys_LanePlanSwimmers", dupPlaces.Count);

            // Лента «Since publishing» (CF8): у строки свой Id — пловца просто переписываем. FK каскадный:
            // без переноса удаление дубля унесло бы строки ленты.
            var dupEvents = await db.LanePlanEvents.Where(e => e.SwimmerId == duplicate.Id).ToListAsync(ct);
            foreach (var e in dupEvents) e.SwimmerId = canonical.Id;
            Note(res, "Sys_LanePlanEvents", dupEvents.Count);

            // Клуб пловца (Р95/Р98): FK у этих таблиц нет, поэтому без явного шага склейка
            // оставляла бы сирот (18.11.2026: кандидат #64566 висел на дашборде без пловца).
            // Журнал смен — история, переезжает к канону, как и результаты. Кандидат — состояние,
            // посчитанное по карточке ДУБЛЯ: у канона карточка своя, кандидата для него заведёт
            // следующий импорт или --refresh-swimmer-clubs, — строку дубля просто удаляем.
            var clubChanges = await db.SwimmerClubChanges.Where(c => c.SwimmerId == duplicate.Id).ToListAsync(ct);
            foreach (var c in clubChanges) c.SwimmerId = canonical.Id;
            Note(res, "Sys_SwimmerClubChanges", clubChanges.Count);

            if (await db.SwimmerClubCandidates.FirstOrDefaultAsync(c => c.SwimmerId == duplicate.Id, ct) is { } dupCandidate)
            {
                db.SwimmerClubCandidates.Remove(dupCandidate);
                res.Actions.Add("Sys_SwimmerClubCandidates: кандидат дубля удалён");
            }
            // Ответ loglig по карточке дубля (Р112) — кэш, у канона свой loglig-id и свой ответ.
            if (await db.SwimmerLogligClubs.FirstOrDefaultAsync(x => x.SwimmerId == duplicate.Id, ct) is { } dupLoglig)
            {
                db.SwimmerLogligClubs.Remove(dupLoglig);
                res.Actions.Add("Sys_SwimmerLogligClubs: ответ loglig дубля удалён");
            }

            // Сверка рекордов (RecordVerifications) помнит пловца найденного заплыва — тоже без FK.
            // Заплыв переехал к канону выше, ссылка на пловца идёт за ним (до следующей «Сверить»).
            var verifications = await db.RecordVerifications.Where(v => v.SwimmerId == duplicate.Id).ToListAsync(ct);
            foreach (var v in verifications) v.SwimmerId = canonical.Id;
            Note(res, "RecordVerifications", verifications.Count);

            var appUsers = await db.AppUsers.Where(u => u.SwimmerId == duplicate.Id).ToListAsync(ct);
            foreach (var u in appUsers) u.SwimmerId = canonical.Id;
            Note(res, "Sys_AppUsers.SwimmerId", appUsers.Count);

            // Дозаполнение пустых полей канонического из дубля (данные не теряем).
            if (string.IsNullOrEmpty(canonical.Gender) && !string.IsNullOrEmpty(duplicate.Gender))
            { canonical.Gender = duplicate.Gender; res.Actions.Add("Swimmer.Gender ← дубль"); }
            if (canonical.ClubId is null && duplicate.ClubId is not null)
            { canonical.ClubId = duplicate.ClubId; res.Actions.Add("Swimmer.ClubId ← дубль"); }
            if (canonical.CountryId is null && duplicate.CountryId is not null)
            { canonical.CountryId = duplicate.CountryId; res.Actions.Add("Swimmer.CountryId ← дубль"); }
            // Ивритское имя — как английское: у канонического его нет вовсе (бывают карточки только с EN) — берём
            // у дубля. Иначе имя на витрине (иврит по умолчанию) пропадало: склейка #62965 ← #64258, 09.12.2026.
            if (string.IsNullOrEmpty(canonical.LastName) && string.IsNullOrEmpty(canonical.FirstName)
                && !string.IsNullOrEmpty(duplicate.LastName))
            {
                canonical.LastName = duplicate.LastName;
                canonical.FirstName = duplicate.FirstName;
                res.Actions.Add("Swimmer.FirstName/LastName ← дубль");
            }
            if (string.IsNullOrEmpty(canonical.LastNameEn) && !string.IsNullOrEmpty(duplicate.LastNameEn))
            {
                canonical.LastNameEn = duplicate.LastNameEn;
                canonical.FirstNameEn = duplicate.FirstNameEn;
                res.Actions.Add("Swimmer.*NameEn ← дубль");
            }
            if (string.IsNullOrEmpty(canonical.SwimmerOrgId) && !string.IsNullOrEmpty(duplicate.SwimmerOrgId))
            { canonical.SwimmerOrgId = duplicate.SwimmerOrgId; res.Actions.Add("Swimmer.SwimmerOrgId ← дубль"); }
            if (string.IsNullOrEmpty(canonical.AvatarUrl) && !string.IsNullOrEmpty(duplicate.AvatarUrl))
            { canonical.AvatarUrl = duplicate.AvatarUrl; res.Actions.Add("Swimmer.AvatarUrl ← дубль"); }
            if (canonical.FullBirthDate is null && duplicate.FullBirthDate is { } birth && birth.Year == canonical.BirthYear)
            { canonical.FullBirthDate = birth; res.Actions.Add("Swimmer.FullBirthDate ← дубль"); }
            MoveLoglig(canonical, duplicate, res);

            db.Swimmers.Remove(duplicate);
            res.Actions.Add($"Swimmer {duplicate.Id} удалён");
            res.Status = dryRun ? "dry-run" : "merged";
        }

        if (dryRun)
        {
            // План собран tracked-изменениями — откатываем трекер, БД не трогаем.
            db.ChangeTracker.Clear();
            return report;
        }

        await db.SaveChangesAsync(ct); // один SaveChanges = одна транзакция
        return report;
    }

    /// <summary>Живая привязка к loglig: есть id и это не отклонённое предложение.</summary>
    private static bool IsLiveLoglig(Swimm.Domain.Entities.Swimmer s) =>
        s.LogligId != null && s.LogligIdStatus != "Rejected";

    /// <summary>
    /// Привязка к loglig дубля — каноническому, целиком (id, статус, источник, кто и когда).
    /// Раньше склейка её не переносила, и подтверждённая привязка исчезала вместе с дублем
    /// (02.10.2026: #7915 «רותם עין» и #7953 «שחר בית» — перенесли руками SQL-ом). Правило то же,
    /// что у привязки в LogligLinkService: живая привязка вытесняет отклонённую (Rejected) метку;
    /// Rejected дубля не переносится поверх чего-либо. Две живые — конфликт, отсечены выше.
    /// Уникальный индекс IX_Swimmers_LogligId: значение уходит с удаляемой строки и встаёт на
    /// каноническую одним SaveChanges — порядок команд EF выстраивает сам (проверено *PgTests).
    /// </summary>
    private static void MoveLoglig(
        Swimm.Domain.Entities.Swimmer canonical, Swimm.Domain.Entities.Swimmer duplicate, SwimmerMergePairResult res)
    {
        if (duplicate.LogligId is not int dupId) return;

        var take = canonical.LogligId == null
                   || (canonical.LogligIdStatus == "Rejected" && duplicate.LogligIdStatus != "Rejected");
        if (!take)
        {
            res.Actions.Add($"Swimmer.LogligId дубля ({dupId}, {duplicate.LogligIdStatus ?? "без статуса"}) не перенесён — " +
                            $"у canonical {canonical.LogligId} ({canonical.LogligIdStatus ?? "без статуса"})");
            return;
        }

        canonical.LogligId = dupId;
        canonical.LogligIdStatus = duplicate.LogligIdStatus;
        canonical.LogligIdSource = duplicate.LogligIdSource;
        canonical.LogligIdSuggestedByUserId = duplicate.LogligIdSuggestedByUserId;
        canonical.LogligIdSuggestedAt = duplicate.LogligIdSuggestedAt;
        canonical.LogligIdVerifiedAt = duplicate.LogligIdVerifiedAt;
        duplicate.LogligId = null;
        res.Actions.Add($"Swimmer.LogligId ← дубль ({dupId}, {canonical.LogligIdStatus ?? "без статуса"})");
    }

    private static bool IsSynthetic(Swimm.Domain.Entities.Swimmer s) =>
        s.SwimmerOrgId is not null && s.SwimmerOrgId.StartsWith("SYNTH-", StringComparison.Ordinal);

    private static void Note(SwimmerMergePairResult res, string table, int count)
    {
        if (count > 0) res.Actions.Add($"{table}: {count} → canonical");
    }
}
