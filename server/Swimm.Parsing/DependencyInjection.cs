using Microsoft.Extensions.DependencyInjection;
using Swimm.Application.Abstractions;
using Swimm.Parsing.Parsers;
using Swimm.Parsing.Parsers.IsrOrg;
using Swimm.Parsing.Parsers.IsrOrgAgeRecords;
using Swimm.Parsing.Parsers.IsrOrgMastersRecords;
using Swimm.Parsing.Parsers.WorldRecords;
using Swimm.Parsing.RecordSources;

namespace Swimm.Parsing;

public static class DependencyInjection
{
    /// <summary>
    /// Регистрирует парсеры протоколов, IResultSourceProvider и IRecordSourceProvider
    /// (этап 2.6 — обновление рекордов из URL-источников). Singleton: у парсеров нет
    /// instance-состояния (debug-лог — статический и сбрасывается на каждый Parse, т.е. он
    /// и так не переживёт конкурентные прогоны — их сериализует фоновая очередь импорта).
    /// Парсеры регистрируются и как конкретный тип (для record-провайдеров), и как
    /// IFormatParser (для PdfResultSourceProvider) — один и тот же singleton-экземпляр.
    /// </summary>
    public static IServiceCollection AddParsing(this IServiceCollection services)
    {
        services.AddSingleton<IsrOrgParser>();
        services.AddSingleton<IFormatParser>(sp => sp.GetRequiredService<IsrOrgParser>());

        services.AddSingleton<IsrOrgAgeRecordsParser>();
        services.AddSingleton<IFormatParser>(sp => sp.GetRequiredService<IsrOrgAgeRecordsParser>());

        services.AddSingleton<IsrOrgMastersRecordsParser>();
        services.AddSingleton<IFormatParser>(sp => sp.GetRequiredService<IsrOrgMastersRecordsParser>());

        services.AddSingleton<WorldRecordsParser>();
        services.AddSingleton<IFormatParser>(sp => sp.GetRequiredService<WorldRecordsParser>());

        services.AddHttpClient();

        services.AddSingleton<IResultSourceProvider, PdfResultSourceProvider>();

        // Итоговые протоколы внешних источников (Splash Meet Manager) → JSON импорта; читает задача source-docs.
        services.AddSingleton<ISourceProtocolReader, Parsers.SplashMeetManager.SplashProtocolReader>();

        // Сборка JSON импорта из пособытийного источника loglig (data-integrity §10):
        // здесь модель строки импорта и правила возрастных групп.
        services.AddSingleton<ILogligImportBuilder, Parsers.Loglig.LogligImportBuilder>();

        // Автозабор соревнований isr.org.il (фаза 6): singleton — троттлинг общий на процесс
        services.AddSingleton<ICompetitionDiscoveryProvider, Discovery.IsrOrgDiscoveryProvider>();

        // Стартовый лист дня «SL» из PDF, загруженного руками (09.12.2026: :2053 отвечает нам 429).
        services.AddSingleton<IStartListPdfParser, Parsers.Loglig.LogligStartListPdfParser>();

        // Промежуточные эстафет чемпионатов из пособытийных PDF loglig (docs/relays.md).
        services.AddSingleton<IRelaySplitProvider, Discovery.LogligRelaySplitProvider>();
        services.AddSingleton<ISplitSourceProvider, Discovery.LogligSplitSourceProvider>();
        services.AddSingleton<ILogligSplitProbeSource, Discovery.LogligSplitProbeSource>();

        // Даты дисциплин многодневки из сетки loglig (docs/plans/multiday-split-plan.md, М1).
        services.AddSingleton<IDisciplineDateSource, Discovery.LogligDisciplineDateSource>();
        services.AddSingleton<ICollapsedDaysFixer, Discovery.LogligCollapsedDaysFixer>();

        // Резолвер актуальных ссылок на PDF со страницы «שיאי ישראל» — им пользуются
        // оба isr.org.il-источника рекордов, поэтому регистрируется отдельно.
        services.AddSingleton<RecordSources.IsrOrgRecordsPageResolver>();
        services.AddSingleton<IRecordSourceLinksProvider>(
            sp => sp.GetRequiredService<RecordSources.IsrOrgRecordsPageResolver>());

        // Страница-оглавление мастерских МИРОВЫХ рекордов (worldaquatics.com/masters/records):
        // адреса PDF там тоже с датой и GUID, прямую ссылку в конфиг прибивать нечем.
        services.AddSingleton<RecordSources.WaMastersRecordsPageResolver>();
        services.AddSingleton<IRecordSourceLinksProvider>(
            sp => sp.GetRequiredService<RecordSources.WaMastersRecordsPageResolver>());

        // Разбор регламента соревнования (תקנון) для галочек в панели затягивания.
        services.AddSingleton<IRegulationAnalyzer, Parsers.Regulation.RegulationAnalyzer>();

        // Список стран источника (11.1.1) — из него батч Фазы 11 берёт, чьи NR качать.
        services.AddSingleton<IRecordCountriesProvider, WorldAquaticsCountriesProvider>();

        // Национальные рекорды одной страны по её GUID (11.1.3 п. 2) — кирпич батча.
        services.AddSingleton<IRecordCountryFetcher>(sp => new WorldAquaticsCountryFetcher(
            sp.GetRequiredService<IHttpClientFactory>()));

        services.AddSingleton<Parsers.WaMastersRecords.WaMastersRecordsParser>();

        services.AddSingleton<IRecordSourceProvider, WorldRecordsSourceProvider>();
        services.AddSingleton<IRecordSourceProvider, IsrOrgAgeRecordsSourceProvider>();
        services.AddSingleton<IRecordSourceProvider, IsrOrgMastersRecordsSourceProvider>();
        services.AddSingleton<IRecordSourceProvider, WaMastersRecordsSourceProvider>();
        services.AddSingleton<IRecordSourceProvider, WaJuniorRecordsSourceProvider>();
        services.AddSingleton<IRecordSourceProvider, RusJuniorRecordsSourceProvider>();

        return services;
    }
}
