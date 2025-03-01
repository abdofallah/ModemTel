using IqraInfrastructure.Managers.Api;
using IqraInfrastructure.Managers.App;
using IqraInfrastructure.Managers.Modem;
using IqraInfrastructure.Managers.ModemPorts;
using IqraInfrastructure.Managers.Phone;
using IqraInfrastructure.Managers.User;
using IqraInfrastructure.Managers.Webhook;
using IqraInfrastructure.Repositories.Api;
using IqraInfrastructure.Repositories.App;
using IqraInfrastructure.Repositories.Modem;
using IqraInfrastructure.Repositories.Phone;
using IqraInfrastructure.Repositories.User;
using IqraPhysicalNumberApp.Middlewares;
using IqraPhysicalNumberApp.WebSockets;
using Serialib_Port;
using System.Diagnostics;
using System.Net.WebSockets;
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

            await InitalizeBuilder(builder);

            // Add services to the container.
            builder.Services.AddControllersWithViews();

            var app = builder.Build();

            await InitalizeApp(app);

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
        public static async Task InitalizeBuilder(WebApplicationBuilder builder)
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
            builder.Services.AddSingleton(new UserRepository(
                 MongoDatabaseConnectionString,
                 MongoDatabaseName
            ));
            builder.Services.AddSingleton(new UserSessionRepository(
                RedisDatabaseConnectionString
            ));

            // Init Modem Repo
            builder.Services.AddSingleton(new ModemRepository(
                MongoDatabaseConnectionString,
                MongoDatabaseName
            ));
            builder.Services.AddSingleton(new ModemLogsRepository(
                MongoDatabaseConnectionString,
                MongoDatabaseName
            ));

            // Init Phone numbers repo
            builder.Services.AddSingleton(new PhoneNumberRepository(
                MongoDatabaseConnectionString,
                MongoDatabaseName
            ));

            // Init Api key repo
            builder.Services.AddSingleton(new ApiKeyRepository(
                MongoDatabaseConnectionString,
                MongoDatabaseName
            ));

            // Init Call Session Repo
            builder.Services.AddSingleton(new CallSessionRepository(
                MongoDatabaseConnectionString,
                MongoDatabaseName
            ));

            // Init Message Repo
            builder.Services.AddSingleton(new MessageRepository(
                MongoDatabaseConnectionString,
                MongoDatabaseName
            ));

            // INIT Managers
            builder.Services.AddSingleton<UserManager>();
            builder.Services.AddSingleton<ModemPortsService>();
            builder.Services.AddSingleton<ModemPortsManager>();
            builder.Services.AddSingleton<ModemManager>();
            builder.Services.AddSingleton<ApiKeyManager>();
            builder.Services.AddSingleton<PhoneNumberManager>();
            builder.Services.AddSingleton<WebhookManager>();
            builder.Services.AddSingleton<CallManager>();
            builder.Services.AddSingleton<MessageManager>();
        }

        private static async Task InitalizeApp(WebApplication app)
        {
            // Init API Middleware
            app.UseMiddleware<ApiKeyAuthMiddleware>();

            // Implement Websockets
            app.UseWebSockets(new WebSocketOptions
            {
                KeepAliveInterval = TimeSpan.FromSeconds(30)
            });

            app.Use(async (context, next) =>
            {
                if (context.Request.Path.StartsWithSegments("/ws/calls"))
                {
                    if (context.WebSockets.IsWebSocketRequest)
                    {
                        // Extract call ID and token from path/query
                        var path = context.Request.Path.Value;
                        var callId = path.Split('/').Last();
                        var token = context.Request.Query["token"];

                        if (string.IsNullOrEmpty(callId) || string.IsNullOrEmpty(token))
                        {
                            context.Response.StatusCode = 400;
                            await context.Response.WriteAsync("Missing call ID or token");
                            return;
                        }

                        // Handle the WebSocket connection
                        WebSocket webSocket = await context.WebSockets.AcceptWebSocketAsync();
                        var handler = context.RequestServices.GetRequiredService<CallMediaWebSocketHandler>();
                        await handler.HandleWebSocket(context, webSocket, callId, token);
                    }
                    else
                    {
                        context.Response.StatusCode = 400;
                        await context.Response.WriteAsync("WebSocket connection expected");
                    }
                }
                else
                {
                    await next();
                }
            });
        }

    }
}
