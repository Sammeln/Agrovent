using Agrovent.DAL;
using Agrovent.Dispatcher.Services;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

// Строка подключения не хранится в открытом appsettings.json:
// либо appsettings.Local.json (не коммитится), либо переменная окружения
// ConnectionStrings__DefaultConnection. Шаблон — appsettings.Local.Example.json.
builder.Configuration.AddJsonFile("appsettings.Local.json", optional: true, reloadOnChange: true);

builder.Services.AddRazorPages();
builder.Services.AddServerSideBlazor();

// Blazor Server: компонент живёт весь circuit, поэтому Scoped-контекст не годится
// (протухшие данные, параллельные запросы одного контекста). Контекст создаём
// на каждую операцию через фабрику — аналог правила проекта про IServiceScopeFactory.
// Своя фабрика: штатный AddDbContextFactory падает на двух конструкторах DataContext.
builder.Services.AddSingleton<IDbContextFactory<DataContext>, DataContextFactory>();

builder.Services.Configure<DispatcherOptions>(
    builder.Configuration.GetSection(DispatcherOptions.SectionName));

// Единый фоновый снимок папки станка: страницы не выполняют сетевое сканирование.
builder.Services.AddSingleton<MachineGeoIndexService>();
builder.Services.AddHostedService(provider => provider.GetRequiredService<MachineGeoIndexService>());

// Сервисы страниц: сами ходят в БД через IDbContextFactory, состояния не держат.
builder.Services.AddScoped<ComponentStatusService>();
builder.Services.AddScoped<JobService>();
builder.Services.AddScoped<MatchQueueService>();

var app = builder.Build();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error");
}

app.UseStaticFiles();
app.UseRouting();

app.MapBlazorHub();
app.MapFallbackToPage("/_Host");

// Простая проверка «жив ли сайт и видит ли БД» (для мониторинга/отладки на ВМ).
app.MapGet("/health/db", async (IDbContextFactory<DataContext> factory) =>
{
    await using var db = await factory.CreateDbContextAsync();
    var components = await db.Components.CountAsync();
    var pendingJobs = await db.Jobs.CountAsync(j => j.Status == AgroventInfrastructure.Enums.AGR_JobStatus_e.Pending);
    return Results.Text($"ok; components={components}; pendingJobs={pendingJobs}");
});

app.Run();
