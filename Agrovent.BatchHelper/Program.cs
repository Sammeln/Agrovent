using Agrovent.BatchHelper.Jobs;
using Agrovent.BatchHelper.Logging;
using Agrovent.BatchHelper.Options;
using Agrovent.BatchHelper.Services;
using Agrovent.BatchHelper.Workers;
using Agrovent.DAL;
using AgroventInfrastructure.Enums;
using Microsoft.EntityFrameworkCore;

var host = Host.CreateDefaultBuilder(args)
    // TODO: когда появится доступ к nuget.org — добавить пакет
    // Microsoft.Extensions.Hosting.WindowsServices и раскомментировать строку ниже
    // (установка как служба Windows). До этого на ВМ — запуск через Планировщик заданий
    // (допустимо по дорожной карте, этап 2.2).
    //.UseWindowsService(options => options.ServiceName = "Agrovent.BatchHelper")
    .ConfigureAppConfiguration((context, config) =>
    {
        // Строки подключения не храним в открытом appsettings.json:
        // либо appsettings.Local.json (не коммитится), либо переменная окружения
        // ConnectionStrings__DefaultConnection (задаётся в свойствах службы на ВМ).
        config.AddJsonFile("appsettings.Local.json", optional: true, reloadOnChange: true);
    })
    .ConfigureServices((context, services) =>
    {
        // Логирование: консоль (из CreateDefaultBuilder) + файл logs/batchhelper-yyyyMMdd.log.
        services.AddSingleton<ILoggerProvider, FileLoggerProvider>();

        services.Configure<JobWorkerOptions>(context.Configuration.GetSection(JobWorkerOptions.SectionName));
        services.Configure<SyncWorkerOptions>(context.Configuration.GetSection(SyncWorkerOptions.SectionName));
        services.Configure<PlacementOptions>(context.Configuration.GetSection(PlacementOptions.SectionName));
        services.Configure<SolidWorksOptions>(context.Configuration.GetSection(SolidWorksOptions.SectionName));
        services.Configure<MachineFileWatcherOptions>(context.Configuration.GetSection(MachineFileWatcherOptions.SectionName));

        // Пути хранилища для резолва файлов версий: AGR_StoragePaths читает статический AGR_Options
        // (секция "Storage"; ProductionRoot BatchHelper берёт из своей секции "Placements", а не отсюда).
        AgroventInfrastructure.AGR_Options.Initialize(context.Configuration);

        // DataContext — Scoped; воркеры ходят в БД только через IServiceScopeFactory (правило проекта).
        services.AddDbContext<DataContext>(options =>
            options.UseNpgsql(context.Configuration.GetConnectionString("DefaultConnection")));

        // Обработчики заданий. Мапа тип -> обработчик собирается воркером из IEnumerable<IJobHandler>.
        services.AddScoped<IJobHandler, TestJobHandler>();

        // Зеркала ERP (этап 2.1): чтение Oracle + запись COPY/ON CONFLICT в PostgreSQL.
        services.AddScoped<OracleErpReader>();
        services.AddScoped<ErpMirrorWriter>();
        services.AddScoped<IJobHandler, SyncClassifierJobHandler>();
        services.AddScoped<IJobHandler, SyncRemaindersJobHandler>();
        services.AddScoped<IJobHandler, SyncBomJobHandler>();
        services.AddScoped<IJobHandler, SyncLabourJobHandler>();

        // Автосопоставление PartNumber <-> Артикул (этап 2.6).
        services.AddScoped<IJobHandler, MatchArticlesJobHandler>();

        // Обновление целевых папок + ArtifactPlacements (этап 2.4).
        services.AddScoped<PlacementService>();
        services.AddScoped<IJobHandler, UpdatePlacementJobHandler>();

        // Сверка размещений с диском (этап 2.7).
        services.AddScoped<IJobHandler, VerifyPlacementsJobHandler>();

        // Постоянный SolidWorks на одном STA-потоке: общий для GEO и будущих STEP/PDF/GLB.
        services.AddSingleton<SolidWorksSessionService>();
        services.AddSingleton<IHostedService>(provider => provider.GetRequiredService<SolidWorksSessionService>());
        services.AddScoped<IJobHandler, WriteGeoJobHandler>();

        // Зеркало GEO/DXF + FileWatcher: хеши и Placement выполняются через Jobs.
        services.AddScoped<MachineFileIndexService>();
        services.AddScoped<IJobHandler, IndexMachineFileJobHandler>();
        services.AddScoped<IJobHandler, SyncMachineFilesJobHandler>();

        // Остальные SW-зависимые типы пока остаются заглушками.
        services.AddScoped<IJobHandler>(_ => new SwNotAvailableJobHandler(AGR_JobType_e.ConvertDrawing));
        services.AddScoped<IJobHandler>(_ => new SwNotAvailableJobHandler(AGR_JobType_e.ConvertModel));
        services.AddScoped<IJobHandler>(_ => new SwNotAvailableJobHandler(AGR_JobType_e.ConvertGlb));

        services.AddHostedService<JobWorker>();
        services.AddHostedService<SyncWorker>();
        services.AddHostedService<MachineFileWatcherWorker>();
    })
    .Build();

await host.RunAsync();
