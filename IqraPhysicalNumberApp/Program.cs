using IqraInfrastructure.Managers.App;
using IqraInfrastructure.Managers.Modem;
using IqraInfrastructure.Managers.ModemPorts;
using IqraInfrastructure.Managers.User;
using IqraInfrastructure.Repositories.App;
using IqraInfrastructure.Repositories.Modem;
using IqraInfrastructure.Repositories.User;
using Serialib_Port;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;

namespace IqraPhysicalNumberApp
{
    public class Program
    {
        private static readonly string AppVersion = "1.0.0";
        public static async Task Main(string[] args)
        {
#if DEBUG
            AttachDebuggerForLinux();
#endif

            var builder = WebApplication.CreateBuilder(args);

            await InitalizeApp(builder);

            // Add services to the container.
            builder.Services.AddControllersWithViews();

            var app = builder.Build();

            // Configure the HTTP request pipeline.
            if (!app.Environment.IsDevelopment())
            {
                app.UseExceptionHandler("/Home/Error");
                // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
                app.UseHsts();
            }

            app.UseHttpsRedirection();
            app.UseStaticFiles();

            app.UseRouting();

            app.UseAuthorization();

            app.MapControllerRoute(
                name: "default",
                pattern: "{controller=Home}/{action=Index}/{id?}");

            app.Run();
        }

        private static void AttachDebuggerForLinux()
        {
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
            {
                if (!System.Diagnostics.Debugger.IsAttached)
                {
                    bool thisnameofbooldoesntexistcanedit = true; while (thisnameofbooldoesntexistcanedit) { System.Threading.Thread.Sleep(100); if (Debugger.IsAttached) { thisnameofbooldoesntexistcanedit = false; } }

                    var currentDirectory = Directory.GetCurrentDirectory();
                    var currentAppLocation = new FileInfo(Assembly.GetExecutingAssembly().Location).DirectoryName;
                    if (currentDirectory != currentAppLocation)
                    {
                        Directory.SetCurrentDirectory(currentAppLocation);
                    }
                }
            } 
        }
        public static async Task InitalizeApp(WebApplicationBuilder builder)
        {
            // Native Libraries
            SerialNativeLibrary.Initialize();

            // App Initalization

            var appConfig = builder.Configuration;

            // Load App Settings Config
            string? MongoDatabaseConnectionString = appConfig["MongoDatabase:ConnectionString"];
            if (string.IsNullOrEmpty(MongoDatabaseConnectionString))
            {
                throw new Exception("MongoDatabase:ConnectionString not found in appsettings.json");
            }
            string? MongoDatabaseName = appConfig["MongoDatabase:DatabaseName"];
            if (string.IsNullOrEmpty(MongoDatabaseName))
            {
                throw new Exception("MongoDatabase:DatabaseName not found in appsettings.json");
            }
            string? RedisDatabaseConnectionString = appConfig["RedisDatabase:ConnectionString"];
            if (string.IsNullOrEmpty(RedisDatabaseConnectionString))
            {
                throw new Exception("RedisDatabase:ConnectionString not found in appsettings.json");
            }

            // Init App Repo And Manager
            var appRepository = new AppRepository(
                 MongoDatabaseConnectionString,
                 MongoDatabaseName
            );
            var appManager = new AppManager(appRepository);
            await appManager.CheckAndIntializeApp(AppVersion);
            await appManager.CheckAppForUpdate();
            builder.Services.AddSingleton(appManager);

            // Init User Repo And Manager
            var userRepository = new UserRepository(
                 MongoDatabaseConnectionString,
                 MongoDatabaseName
            );
            var userSessionRepository = new UserSessionRepository(
                RedisDatabaseConnectionString
            );
            var userManager = new UserManager(userSessionRepository, userRepository);
            builder.Services.AddSingleton(userManager);

            // Init Modem Repo And Managers
            var modemRepository = new ModemRepository(
                MongoDatabaseConnectionString,
                MongoDatabaseName
            );
            var modemLogsRepository = new ModemLogsRepository(
                MongoDatabaseConnectionString,
                MongoDatabaseName
            );

            // Register ModemPortsService
            var modemPortsService = new ModemPortsService(
                builder.Services.BuildServiceProvider().GetRequiredService<ILogger<ModemPortsService>>(),
                modemRepository,
                modemLogsRepository
            );
            builder.Services.AddSingleton(modemPortsService);

            // Register ModemPortsManager
            var modemPortsManager = new ModemPortsManager(
                builder.Services.BuildServiceProvider().GetRequiredService<ILogger<ModemPortsManager>>(),
                modemPortsService
            );    
            builder.Services.AddSingleton(modemPortsManager);

            // Register Modem Manager
            var modemManager = new ModemManager(modemRepository, modemLogsRepository, modemPortsManager);
            builder.Services.AddSingleton(modemManager);






            // START MODEM SERVICE with delay
            var delayedTask = Task.Run(async () =>
            {
                await Task.Delay(5000);

                CancellationTokenSource modemPortServiceCancellation = new CancellationTokenSource();
                modemPortsManager.StartAsync(modemPortServiceCancellation);
            });
        }
    }
}
