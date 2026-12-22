using Swimm.Application.Mapping;
using Xunit;

namespace Swimm.Tests;

/// <summary>Одно имя клуба в разном оформлении — один ключ (Р143 в docs/data-integrity.md).</summary>
public class CyrillicClubNameIndexTests
{
    [Theory]
    [InlineData("СШ \"Олимп\" г. Тула", "СШ \"Олимп\" г.Тула")]
    [InlineData("СШ \"Олимп\" г. Тула", "СШ \"Олимп\", г.Тула")]
    [InlineData("СШ \"Олимп\" г. Тула", "СШ «Олимп» Тула")]
    [InlineData("КСШОР № 1 г.Тверь", "КСШОР №1 Тверь")]
    [InlineData("СШОР \"Олимп\", г. о. Фрязино", "СШОР \"Олимп\" г. Фрязино")]
    [InlineData("СШОР \"Ижора\" г. СПб", "СШОР \"Ижора\", г.Санкт-Петербург")]
    [InlineData("СК \"Олимп\", г,Санкт-Петербург", "СК \"Олимп\" г.СПб")]
    [InlineData("СШ \"Нижегородец\" г. Н-Н", "СШ \"Нижегородец\" г. Нижний Новгород")]
    [InlineData("НОСШОР \"Дельфин\" г.Н.Новгород", "НОСШОР \"Дельфин\" Н. Новгород")]
    [InlineData("МКСШОР \"Запад\" отд. Семерка г. Москва", "МКСШОР \"Запад\" отд. \"Семёрка\" Москва")]
    [InlineData("СШОР Кировского района г.Пермь", "СШОР Кировского р-на г. Пермь")]
    [InlineData("МАУ ДО СШ \"Олимпия\" Кирово-Чепецк", "СШ \"Олимпия\" г. Кирово-Чепецк")]
    [InlineData("МБУ ДО СШ №18 Уфа", "СШ №18 г. Уфа")]
    [InlineData("МБУ ДО \"СШ № 3\" Чита", "СШ № 3, г.Чита")]
    [InlineData("МУ СШОР № 4 Ярославль", "СШОР № 4 г. Ярославль")]
    [InlineData("МАОУ ДО СШ Радий Н. Новгород", "СШ \"Радий\" Н. Новгород")]
    [InlineData("МКУ ДО \"СШ \"Лидер\" Иркутск", "СШ \"Лидер\" г. Иркутск")]
    [InlineData("МБОУ \"Лицей № 34\" Мытищи", "Лицей №34, Мытищи")]
    [InlineData("\u0043ШОР №1, Курган", "СШОР №1 г. Курган")] // первая буква латинская
    public void SameClub_DifferentSpelling_SameKey(string a, string b) =>
        Assert.Equal(CyrillicClubNameIndex.KeyOf(a), CyrillicClubNameIndex.KeyOf(b));

    [Theory]
    [InlineData("СШ г. Тверь", "КСШОР №1 г. Тверь")]
    [InlineData("СШОР \"Олимп\" Обнинск", "СШОР \"Олимп\" Фрязино")]
    [InlineData("СШОР № 1 Воронеж", "СШОР № 6 Воронеж")]
    [InlineData("ЦСКА г. Москва", "ЦСКА г. Одинцово")]
    [InlineData("СШОР \"Академия спорта\"", "СШОР \"Академия спорта\" Воскресенск")]
    [InlineData("МАП отд. \"Южный\" г.Москва", "МАП отд. \"Ховрино\" г.Москва")]
    [InlineData("МАУ ДО Кострома", "г.Кострома")]
    [InlineData("МУОР г. Москва", "ОР г. Москва")]
    [InlineData("МБУ ДО СШ №5 Шахты", "МБУ ДО СШ №18 Шахты")]
    [InlineData("KOLOS Team Тюмень", "КОЛОС Team Тюмень")] // целиком латинское слово не переводим
    public void DifferentClubs_DifferentKeys(string a, string b) =>
        Assert.NotEqual(CyrillicClubNameIndex.KeyOf(a), CyrillicClubNameIndex.KeyOf(b));

    [Theory]
    [InlineData("הפועל ירושלים")]
    [InlineData("Maccabi Haifa")]
    [InlineData("")]
    [InlineData(null)]
    public void NoCyrillic_NoKey(string? name) => Assert.Null(CyrillicClubNameIndex.KeyOf(name));

    [Fact]
    public void Tombstone_LeadsToLiveClub_PseudoIsIgnored()
    {
        var index = new CyrillicClubNameIndex([
            new(1, "СШ \"Олимп\" г. Тула", "", MergedIntoId: 3, IsPseudo: false),
            new(3, "Олимп Тула", "", null, false),
            new(4, "Россия", "", null, IsPseudo: true),
        ]);

        Assert.Equal(3, index.Find("СШ \"Олимп\" Тула"));
        Assert.Null(index.Find("Россия"));
    }

    [Fact]
    public void LiveNamesake_BeatsTombstone()
    {
        var index = new CyrillicClubNameIndex([
            new(1, "СШ г.Тула", "", MergedIntoId: 2, IsPseudo: false),
            new(2, "СШОР г.Тула", "", null, false),
            new(5, "СШ г. Тула", "", null, false),
        ]);

        Assert.Equal(5, index.Find("СШ, г.Тула"));
    }

    [Theory] // Р145: протокол печатает не больше 30 знаков
    [InlineData("СШОР \"Академия спорта\" Воскрес", "СШОР \"Академия спорта\" Воскресенск")]
    [InlineData("СШОР по ВВС \"Невская волна\" СП", "СШОР по ВВС \"Невская волна\", г.СПб")]
    [InlineData("СШ \"Русский медведь\" г. Серпух", "МБУ СШ \"Русский медведь\" Серпухов")]
    public void TruncatedName_FindsFullOne(string cut, string full) =>
        Assert.Equal(1, IndexOf(full).FindTruncated(cut));

    [Fact]
    public void FileCutsNames_WhenLongerNamesAreFewer()
    {
        const string cut = "Федерация плавания г. Мурманск";
        Assert.True(CyrillicClubNameIndex.FileCutsNames([cut, "ЦСКА", null]));
        const string longer = "СШ \"Спартак-Орехово\" г.Орехово-Зуево";
        Assert.True(CyrillicClubNameIndex.FileCutsNames([cut, "СШОР \"Академия спорта\" Воскрес", longer, longer]));
        Assert.False(CyrillicClubNameIndex.FileCutsNames([cut, cut, longer]));
        Assert.False(CyrillicClubNameIndex.FileCutsNames(["ЦСКА"]));
    }

    [Fact]
    public void TruncatedName_TwoCandidates_NotGuessed() =>
        Assert.Null(IndexOf("СШОР \"Академия спорта\" Воскресенск", "СШОР \"Академия спорта\" Воскресенское")
            .FindTruncated("СШОР \"Академия спорта\" Воскрес"));

    [Theory] // короче 30 знаков — имя напечатано целиком, продолжение значит другой клуб
    [InlineData("СШОР \"Академия спорта\"")]
    [InlineData("СШ \"Академия спорта\" Воскрес")]
    public void ShorterName_IsNotTruncated(string name) =>
        Assert.Null(IndexOf("СШОР \"Академия спорта\" Воскресенск").FindTruncated(name));

    private static CyrillicClubNameIndex IndexOf(params string[] names) =>
        new(names.Select((n, i) => new ClubAliasClub(i + 1, n, null, null, false)));
}
