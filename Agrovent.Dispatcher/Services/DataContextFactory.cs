using Agrovent.DAL;
using Microsoft.EntityFrameworkCore;

namespace Agrovent.Dispatcher.Services
{
    /// <summary>
    /// Фабрика DataContext для Blazor Server: контекст создаётся на каждую операцию,
    /// а не живёт весь circuit (правило проекта о долгоживущих сервисах).
    /// Своя реализация, потому что штатный AddDbContextFactory падает: у DataContext
    /// два применимых конструктора (пустой и IConfiguration) — ActivatorUtilities
    /// не может выбрать. Используется конструктор с IConfiguration, строку подключения
    /// читает OnConfiguring самого DataContext (как в add-in и BatchHelper).
    /// </summary>
    public class DataContextFactory : IDbContextFactory<DataContext>
    {
        private readonly IConfiguration _configuration;

        #region CTOR
        public DataContextFactory(IConfiguration configuration)
        {
            _configuration = configuration;
        }
        #endregion

        #region METHODS
        public DataContext CreateDbContext() => new(_configuration);
        #endregion
    }
}
