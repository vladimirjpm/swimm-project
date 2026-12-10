namespace Swimm.Application.Mapping;

/// <summary>
/// Процесс, который ходит на <c>loglig.com:2053</c> (docs/plans/loglig-week-budget-plan.md §2): у прода и ProdAdmin
/// разные адреса для loglig, поэтому и счёт с потолком у каждого свой. Один на процесс — singleton из <c>Program.cs</c>.
/// </summary>
/// <param name="Name"><see cref="Prod"/>, <see cref="ProdAdmin"/> или <see cref="Local"/> — колонка счётчика.</param>
/// <param name="RunsPulls">
/// Идут ли в этом процессе заборы по расписанию (discovery, start-list, results-auto). Нет — резерв на заборы 0:
/// ручная работа идёт до потолка (§3).
/// </param>
public sealed record Loglig2053Process(string Name, bool RunsPulls)
{
    public const string Prod = "prod";
    public const string ProdAdmin = "prodadmin";
    public const string Local = "local";

    /// <summary>Имя процесса по имени среды: <c>Production</c> → prod, <c>ProdAdmin</c> → prodadmin, остальное → local.</summary>
    public static string NameFor(string environmentName) => environmentName switch
    {
        "Production" => Prod,
        "ProdAdmin" => ProdAdmin,
        _ => Local,
    };

    /// <summary>Без регистрации из <c>Program.cs</c> (тесты, сборки без хоста): локальный, без заборов.</summary>
    public static Loglig2053Process Default { get; } = new(Local, RunsPulls: false);
}
