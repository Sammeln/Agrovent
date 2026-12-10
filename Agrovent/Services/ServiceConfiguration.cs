using System.IO;
using Agrovent.DAL;
using Agrovent.DAL.Services;
using Agrovent.DAL.Services.Repositories;
using Agrovent.Infrastructure.Interfaces;
using Agrovent.Infrastructure.Services;
using Agrovent.Models;
using Agrovent.Services;
using Agrovent.ViewModels.TaskPane;
using Agrovent.ViewModels.Windows;
using AgroventInfrastructure;
using AgroventInfrastructure.Interfaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Xarial.XCad.SolidWorks;

namespace Agrovent
{
    public static class ServiceConfiguration
    {
        public static IServiceCollection ConfigureServices(this IServiceCollection services)
        {
            // 1. Конфигурация
            var appStr = Path.GetDirectoryName(System.Reflection.Assembly.GetExecutingAssembly().Location);
            var userSettingsPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Agrovent", "appsettings.json");
            var configuration = new ConfigurationBuilder()
                .SetBasePath(appStr)
                .AddJsonFile("Resources/appsettings.json", optional: false, reloadOnChange: true)
                .AddJsonFile(userSettingsPath, optional: true, reloadOnChange: false)
                .Build();

            services.AddSingleton<IConfiguration>(configuration);
            AGR_Options.Initialize(configuration);

            // 2. Пользователь
            services.Configure<AGR_User>(configuration.GetSection("User"));
            services.AddSingleton<IAGR_User>(provider =>
            {
                var userOptions = provider.GetRequiredService<IOptions<AGR_User>>();
                return userOptions.Value;
            });

            // 3. Логирование
            services.AddLogging(configure =>
            {
                configure.AddConsole();
                configure.AddDebug();
                configure.SetMinimumLevel(LogLevel.Debug);
            });

            // 4. База данных
            services.AddDbContext<DataContext>(options =>
            {
                options.UseNpgsql(configuration.GetConnectionString("DefaultConnection"));
                //options.EnableSensitiveDataLogging();
                //options.UseQueryTrackingBehavior(QueryTrackingBehavior.TrackAll);
            },
                ServiceLifetime.Scoped);


            // 5. Репозитории
            services.AddTransient<IUnitOfWork, UnitOfWork>();
            services.AddScoped<IAGR_ComponentVersionService, ComponentVersionService>();
            services.AddTransient<IAGR_ComponentRepository, ComponentRepository>();
            services.AddTransient<IAGR_TechnologicalProcessRepository, AGR_TechnologicalProcessRepository>();


            // 6. Сервисы
            services.AddScoped<IAGR_ComponentViewModelFactory, AGR_ComponentViewModelFactory>();
            services.AddScoped<IComponentDataService, ComponentDataService>();
            services.AddSingleton<IAGR_ViewModelCacheService, AGR_ViewModelCacheService>();
            services.AddSingleton<IAGR_EditLockService, AGR_EditLockService>();
            services.AddSingleton<IAGR_ReleaseService, AGR_ReleaseService>();
            services.AddSingleton<IAGR_MarkerService, AGR_MarkerService>();
            services.AddSingleton<AGR_GeoSettingsService>();
            services.AddSingleton<AGR_GeoExportService>();
            services.AddSingleton<IAGR_CommandService, AGR_CommandService>(provider =>
               new AGR_CommandService(
                   provider.GetRequiredService<ILogger<AGR_CommandService>>(),
                   provider.GetRequiredService<IAGR_ComponentVersionService>(),
                   provider, // Передаем IServiceProvider
                   provider.GetRequiredService<IAGR_ViewModelCacheService>(),
                   provider.GetRequiredService<IAGR_ComponentViewModelFactory>(),
                   provider.GetRequiredService<ISwApplication>(),
                   provider.GetRequiredService<IAGR_EditLockService>(),
                   provider.GetRequiredService<IAGR_ReleaseService>()
               ));

            // 7. ViewModels (если нужно)
            services.AddSingleton<AGR_TaskPaneViewModel>();
            services.AddSingleton<AGR_ComponentRegistryVM>();
            services.AddSingleton<IAGR_SaveProgressVM, AGR_SaveProgressVM>();
            services.AddSingleton<AGR_ComponentRegistryTaskPaneVM>();

            return services;
        }
    }
}