using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Swimm.Application.Abstractions;
using Swimm.Application.Mapping;
using Swimm.Infrastructure;
using Swimm.Infrastructure.Services.LogligBudget;
using Swimm.Infrastructure.Services.OutboundPace;
using Xunit;

namespace Swimm.Tests;

/// <summary>
/// Регистрация потолка :2053 в <c>AddInfrastructure</c>: граф собирается, писатель и чтение «закрыто до» — хостовые
/// службы, процесс из <c>Program.cs</c> (зарегистрирован раньше) побеждает умолчание. В базу никто не ходит.
/// </summary>
public class Loglig2053RegistrationTests
{
    private static ServiceProvider Build(Loglig2053Process? process)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:DefaultConnection"] = "Host=localhost;Port=5445;Database=none;Username=none;Password=none",
        }).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddMemoryCache();
        if (process is not null) services.AddSingleton(process);
        services.AddInfrastructure(configuration);
        return services.BuildServiceProvider();
    }

    [Fact]
    public void Graph_Resolves_WithDefaultProcess()
    {
        using var sp = Build(null);

        Assert.IsType<Loglig2053DayBudget>(sp.GetRequiredService<ILoglig2053Budget>());
        Assert.IsType<Loglig2053ForecastReserve>(sp.GetRequiredService<ILoglig2053Reserve>());
        Assert.NotNull(sp.GetRequiredService<OutboundPaceHandler>());
        Assert.NotNull(sp.GetRequiredService<Loglig2053BlockKeeper>());
        Assert.Equal(Loglig2053Process.Default, sp.GetRequiredService<Loglig2053Process>());
        Assert.Same(sp.GetRequiredService<Loglig2053CountWriter>(),
            sp.GetServices<IHostedService>().OfType<Loglig2053CountWriter>().Single());
    }

    [Fact]
    public void ProgramProcess_WinsOverDefault()
    {
        using var sp = Build(new Loglig2053Process(Loglig2053Process.Prod, RunsPulls: true));
        Assert.Equal(new Loglig2053Process("prod", true), sp.GetRequiredService<Loglig2053Process>());
        Assert.Single(sp.GetServices<Loglig2053Process>());
    }
}
