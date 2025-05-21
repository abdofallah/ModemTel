using MTInfrastructure.Managers.Api;
using MTInfrastructure.Managers.App;
using MTInfrastructure.Managers.Modem;
using MTInfrastructure.Managers.ModemPorts;
using MTInfrastructure.Managers.Phone;
using MTInfrastructure.Managers.User;
using MTInfrastructure.Managers.Webhook;
using MTInfrastructure.Repositories.Api;
using MTInfrastructure.Repositories.App;
using MTInfrastructure.Repositories.Modem;
using MTInfrastructure.Repositories.Phone;
using MTInfrastructure.Repositories.User;
using Microsoft.OpenApi.Models;
using ModemTelApp.Middlewares;
using Serialib_Port;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using MTInfrastructure.Managers.ModemTelML;
using MTInfrastructure.Managers.Audio;
using MTCore.Interfaces.Audio;

namespace ModemTelApp
{
    public class Program
    {
        private static readonly string AppVersion = "1.0.0";
        public static async Task Main(string[] args)
        {
#if DEBUG
            if (!args.Any(s => s.Contains("--skip-attach-debugger")))
            {
                WaitForAttachDebuggerForLinux();
            }
#endif

            var builder = WebApplication.CreateBuilder(args);

            builder.Services.AddHttpClient("WebhookClient", client =>
            {
                client.Timeout = TimeSpan.FromSeconds(10);
            });
            builder.Services.AddHttpClient("ModemTelMLClient", client =>
            {
                client.Timeout = TimeSpan.FromSeconds(10); 
                client.DefaultRequestHeaders.Add("User-Agent", $"ModemTel/{System.Reflection.Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "1.0.0"}");
            });

            await InitalizeBuilder(builder);

            builder.Services.AddControllersWithViews();

            var app = builder.Build();

            InitalizeApp(app);

            app.UseStaticFiles();
            app.UseRouting();
            app.UseAuthorization();

            app.MapControllerRoute(
                name: "default",
                pattern: "{controller=Home}/{action=Index}/{id?}");

            app.Run();
        }
 
        private static void WaitForAttachDebuggerForLinux()
        {
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
            {
                if (!System.Diagnostics.Debugger.IsAttached)
                {
                    bool youchangethiswhendebuggerhitstobreakloop = true;
                    while (youchangethiswhendebuggerhitstobreakloop) {
                        System.Threading.Thread.Sleep(100);
                        if (Debugger.IsAttached) { break; }
                    }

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
            appManager.CheckAppForUpdate();
            builder.Services.AddSingleton(appManager);

            // Init User Repo
            UserRepository userRepository = new UserRepository(
                 MongoDatabaseConnectionString,
                 MongoDatabaseName
            );
            builder.Services.AddSingleton<UserRepository>(userRepository);

            UserSessionRepository userSessionRepository = new UserSessionRepository(
                RedisDatabaseConnectionString
            );
            builder.Services.AddSingleton<UserSessionRepository>(userSessionRepository);

            // Init Modem Repo
            ModemRepository modemRepository = new ModemRepository(
                MongoDatabaseConnectionString,
                MongoDatabaseName
            );
            builder.Services.AddSingleton<ModemRepository>(modemRepository);

            ModemLogsRepository modemLogsRepository = new ModemLogsRepository(
                MongoDatabaseConnectionString,
                MongoDatabaseName
            );
            builder.Services.AddSingleton<ModemLogsRepository>(modemLogsRepository);

            // Init Phone numbers repo
            PhoneNumberRepository phoneNumberRepository = new PhoneNumberRepository(
                MongoDatabaseConnectionString,
                MongoDatabaseName
            );
            builder.Services.AddSingleton<PhoneNumberRepository>(phoneNumberRepository);

            // Init Api key repo
            ApiKeyRepository apiKeyRepository = new ApiKeyRepository(
                MongoDatabaseConnectionString,
                MongoDatabaseName
            );
            builder.Services.AddSingleton<ApiKeyRepository>(apiKeyRepository);

            // Init Call Session Repo
            CallSessionRepository callSessionRepository = new CallSessionRepository(
                MongoDatabaseConnectionString,
                MongoDatabaseName
            );
            builder.Services.AddSingleton<CallSessionRepository>(callSessionRepository);

            // Init Message Repo
            MessageRepository messageRepository = new MessageRepository(
                MongoDatabaseConnectionString,
                MongoDatabaseName
            );
            builder.Services.AddSingleton<MessageRepository>(messageRepository);

            // INIT Managers
            WebhookManager webhookManager = new WebhookManager(
                builder.Services.BuildServiceProvider().GetRequiredService<ILogger<WebhookManager>>(),
                builder.Services.BuildServiceProvider().GetRequiredService<IHttpClientFactory>()
            );
            builder.Services.AddSingleton<WebhookManager>(webhookManager);

            ApiKeyManager apiKeyManager = new ApiKeyManager(
                apiKeyRepository,
                builder.Services.BuildServiceProvider().GetRequiredService<ILogger<ApiKeyManager>>()
            );
            builder.Services.AddSingleton<ApiKeyManager>(apiKeyManager);

            UserManager userManager = new UserManager(
                userSessionRepository,
                userRepository
            );
            builder.Services.AddSingleton<UserManager>(userManager);

            ModemPortsService modemPortsService = new ModemPortsService(
                builder.Services.BuildServiceProvider().GetRequiredService<ILogger<ModemPortsService>>(),
                modemRepository,
                modemLogsRepository
            );
            builder.Services.AddSingleton<ModemPortsService>(modemPortsService);

            ModemPortsManager modemPortsManager = new ModemPortsManager(
                builder.Services.BuildServiceProvider().GetRequiredService<ILogger<ModemPortsManager>>(),
                modemPortsService
            );
            builder.Services.AddSingleton<ModemPortsManager>(modemPortsManager);

            PhoneNumberManager phoneNumberManager = new PhoneNumberManager(
                phoneNumberRepository,
                modemPortsManager,
                builder.Services.BuildServiceProvider().GetRequiredService<ILogger<PhoneNumberManager>>()
            );
            builder.Services.AddSingleton<PhoneNumberManager>(phoneNumberManager);

            ClientStreamConnectorService clientStreamConnectorService = new ClientStreamConnectorService(
                builder.Services.BuildServiceProvider().GetRequiredService<ILogger<ClientStreamConnectorService>>(),
                callSessionRepository,
                modemPortsManager
            );
            builder.Services.AddSingleton<ClientStreamConnectorService>(clientStreamConnectorService);

            PiperTTSService piperTTSService = new PiperTTSService(
                    builder.Services.BuildServiceProvider().GetRequiredService<ILogger<PiperTTSService>>()
            );
            builder.Services.AddSingleton<ITTSService>(piperTTSService);
            await piperTTSService.Init();

            AudioPlaybackService audioPlaybackService = new AudioPlaybackService(
                builder.Services.BuildServiceProvider().GetRequiredService<ILogger<AudioPlaybackService>>()
            );
            builder.Services.AddSingleton<AudioPlaybackService>(audioPlaybackService);

            ModemTelMLExecutorService modemTelMLExecutorService = new ModemTelMLExecutorService(
                builder.Services.BuildServiceProvider().GetRequiredService<ILogger<ModemTelMLExecutorService>>(),
                modemPortsManager,
                clientStreamConnectorService,
                callSessionRepository,
                piperTTSService,
                audioPlaybackService
            );
            builder.Services.AddSingleton<ModemTelMLExecutorService>(modemTelMLExecutorService);

            CallManager callManager = new CallManager(
                callSessionRepository,
                phoneNumberManager,
                modemPortsManager,
                webhookManager,
                modemTelMLExecutorService,
                builder.Services.BuildServiceProvider().GetRequiredService<IConfiguration>(),
                builder.Services.BuildServiceProvider().GetRequiredService<ILogger<CallManager>>(),
                clientStreamConnectorService
            );
            builder.Services.AddSingleton<CallManager>(callManager);

            clientStreamConnectorService.SetDependencies(callManager);

            MessageManager messageManager = new MessageManager(
                messageRepository,
                phoneNumberManager,
                modemPortsManager,
                webhookManager,
                builder.Services.BuildServiceProvider().GetRequiredService<ILogger<MessageManager>>()
            );
            builder.Services.AddSingleton<MessageManager>(messageManager);

            ModemManager modemManager = new ModemManager(
                modemRepository,
                modemLogsRepository,
                modemPortsManager,
                phoneNumberManager,
                callSessionRepository
            );
            builder.Services.AddSingleton<ModemManager>(modemManager);

            // Resolve Circular Dependencies
            modemPortsService.SetDependencies(phoneNumberManager, callManager, messageManager);

            // Init Swagger for API
            builder.Services.AddEndpointsApiExplorer();
            builder.Services.AddSwaggerGen(c =>
            {
                c.SwaggerDoc("v1", new OpenApiInfo
                {
                    Title = "Iqra Physical Number API",
                    Version = "v1",
                    Description = "API for making calls and sending messages",
                });

                // Add API key authorization
                c.AddSecurityDefinition("ApiKey", new OpenApiSecurityScheme
                {
                    Description = "API key needed to access the endpoints. X-API-Key: YOUR_API_KEY",
                    In = ParameterLocation.Header,
                    Name = "X-API-Key",
                    Type = SecuritySchemeType.ApiKey
                });

                c.AddSecurityRequirement(new OpenApiSecurityRequirement
                {
                    {
                        new OpenApiSecurityScheme
                        {
                            Reference = new OpenApiReference
                            {
                                Type = ReferenceType.SecurityScheme,
                                Id = "ApiKey"
                            }
                        },
                        new string[] { }
                    }
                });

                // Set XML comments path
                var xmlFile = $"{Assembly.GetExecutingAssembly().GetName().Name}.xml";
                var xmlPath = Path.Combine(AppContext.BaseDirectory, xmlFile);
                if (File.Exists(xmlPath))
                {
                    c.IncludeXmlComments(xmlPath);
                }

                // Group endpoints by controller
                c.TagActionsBy(api => new[] { api.GroupName ?? api.ActionDescriptor.RouteValues["controller"] });

                // Filter to include only endpoints with path starting with "/api"
                c.DocInclusionPredicate((docName, apiDesc) =>
                {
                    if (apiDesc.RelativePath == null)
                        return false;

                    return apiDesc.RelativePath.StartsWith("api/");
                });
            });

            // CORS Management
            builder.Services.AddCors(options =>
            {
                options.AddPolicy("AllowAnyDebug", builder =>
                {
                    builder
                        .SetIsOriginAllowed(_ => true)
                        .AllowAnyMethod()
                        .AllowAnyHeader()
                        .AllowCredentials();
                });
            });

            // Start Ports Service
            var modemScanTask = Task.Run(async () =>
            {
                modemPortsManager.StartAsync(new CancellationTokenSource());
            });
        }

        private static void InitalizeApp(WebApplication app)
        {
            // CORS Enable
            #if DEBUG
                app.UseCors("AllowAnyDebug");
            #endif

            // Init API Middleware
            app.UseMiddleware<ApiKeyAuthMiddleware>();

            // Enable Swagger in all environments
            app.UseSwagger();
            app.UseSwaggerUI(c =>
            {
                c.SwaggerEndpoint("/swagger/v1/swagger.json", "Phone System API v1");
                c.RoutePrefix = "api/v1/docs";

                if (!app.Environment.IsDevelopment())
                {
                    c.ConfigObject.AdditionalItems.Add("persistAuthorization", "true");
                }
            });
        }
    }
}
