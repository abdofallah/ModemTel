using MTInfrastructure.Managers.Api;
using MTInfrastructure.Managers.App;
using MTInfrastructure.Managers.Live;
using MTInfrastructure.Managers.Modem;
using MTInfrastructure.Managers.Modem.Quectel;
using MTInfrastructure.Managers.ModemPorts;
using MTInfrastructure.Managers.Phone;
using MTInfrastructure.Managers.Proxy;
using MTInfrastructure.Managers.Recordings;
using MTInfrastructure.Managers.Proxy.DataPath;
using MTInfrastructure.Managers.User;
using MTInfrastructure.Managers.Webhook;
using MTInfrastructure.Repositories.Api;
using MTInfrastructure.Repositories.App;
using MTInfrastructure.Repositories.Modem;
using MTInfrastructure.Repositories.Phone;
using MTInfrastructure.Repositories.Proxy;
using MTInfrastructure.Repositories.User;
using MTInfrastructure.Repositories.Webhook;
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
                client.MaxResponseContentBufferSize = 1024 * 1024;
            }).RemoveAllLoggers();
            builder.Services.AddHttpClient("GitHubClient", client =>
            {
                client.Timeout = TimeSpan.FromSeconds(10);
                client.MaxResponseContentBufferSize = 1024 * 1024;
                client.DefaultRequestHeaders.Add("User-Agent", $"ModemTel/{AppVersion}");
                client.DefaultRequestHeaders.Add("Accept", "application/vnd.github+json");
            });
            builder.Services.AddHttpClient(TelemetryManager.HttpClientName, client =>
            {
                client.Timeout = TimeSpan.FromSeconds(10);
                client.MaxResponseContentBufferSize = 64 * 1024;
                client.DefaultRequestHeaders.Add("User-Agent", $"ModemTel/{AppVersion}");
            });
            builder.Services.AddHttpClient("ModemTelMLClient", client =>
            {
                client.Timeout = TimeSpan.FromSeconds(10); 
                client.DefaultRequestHeaders.Add("User-Agent", $"ModemTel/{System.Reflection.Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "1.0.0"}");
            }).RemoveAllLoggers();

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

            builder.Configuration.AddJsonFile("appsettings.Local.json", optional: true, reloadOnChange: false);
            builder.Configuration.AddEnvironmentVariables();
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

            LongSmsRepository longSmsRepository = new LongSmsRepository(
                MongoDatabaseConnectionString,
                MongoDatabaseName
            );

            // Init Usage Limit Repo
            UsageLimitRepository usageLimitRepository = new UsageLimitRepository(
                MongoDatabaseConnectionString,
                MongoDatabaseName
            );
            builder.Services.AddSingleton<UsageLimitRepository>(usageLimitRepository);

            // Init Notification Repo
            NotificationRepository notificationRepository = new NotificationRepository(
                MongoDatabaseConnectionString,
                MongoDatabaseName
            );
            builder.Services.AddSingleton<NotificationRepository>(notificationRepository);

            // Init Proxy Repo
            ProxyRepository proxyRepository = new ProxyRepository(
                MongoDatabaseConnectionString,
                MongoDatabaseName
            );
            builder.Services.AddSingleton<ProxyRepository>(proxyRepository);

            // INIT Managers
            WebhookManager webhookManager = new WebhookManager(
                builder.Services.BuildServiceProvider().GetRequiredService<ILogger<WebhookManager>>(),
                builder.Services.BuildServiceProvider().GetRequiredService<IHttpClientFactory>()
            );
            builder.Services.AddSingleton<WebhookManager>(webhookManager);

            LiveEventsManager liveEventsManager = new LiveEventsManager();
            builder.Services.AddSingleton<LiveEventsManager>(liveEventsManager);

            SmtpEmailService smtpEmailService = new SmtpEmailService(
                builder.Services.BuildServiceProvider().GetRequiredService<ILogger<SmtpEmailService>>(),
                appConfig.GetSection("Smtp").Get<SmtpOptions>() ?? new SmtpOptions()
            );
            builder.Services.AddSingleton<SmtpEmailService>(smtpEmailService);

            AppSettingsManager appSettingsManager = new AppSettingsManager(
                appRepository,
                smtpEmailService,
                builder.Services.BuildServiceProvider().GetRequiredService<ILogger<AppSettingsManager>>()
            );
            builder.Services.AddSingleton<AppSettingsManager>(appSettingsManager);

            NotificationManager notificationManager = new NotificationManager(
                notificationRepository,
                appSettingsManager,
                webhookManager,
                smtpEmailService,
                liveEventsManager,
                builder.Services.BuildServiceProvider().GetRequiredService<ILogger<NotificationManager>>()
            );
            builder.Services.AddSingleton<NotificationManager>(notificationManager);

            UpdateManager updateManager = new UpdateManager(
                AppVersion,
                appConfig.GetSection("Updates").Get<UpdateOptions>() ?? new UpdateOptions(),
                builder.Services.BuildServiceProvider().GetRequiredService<IHttpClientFactory>(),
                notificationManager,
                builder.Services.BuildServiceProvider().GetRequiredService<ILogger<UpdateManager>>()
            );
            builder.Services.AddSingleton<UpdateManager>(updateManager);

            PlanRepository planRepository = new PlanRepository(
                MongoDatabaseConnectionString,
                MongoDatabaseName
            );
            builder.Services.AddSingleton<IPlanStore>(planRepository);

            webhookManager.SetDependencies(new WebhookEventRepository(MongoDatabaseConnectionString, MongoDatabaseName), new WebhookSources
            {
                GetNumber = async id => await phoneNumberRepository.GetPhoneNumberById(id),
                GetPlan = planRepository.GetPlan,
                GetSettings = appRepository.GetAppSettingsData,
                GetMessage = async id => await messageRepository.GetMessageById(id),
                AddCallLog = callSessionRepository.AddLogToCallSession,
                SetNotificationStatus = notificationRepository.SetWebhookStatus
            });
            await webhookManager.Outbox.Start();

            PlanManager planManager = new PlanManager(
                planRepository,
                new PlanNumbers(phoneNumberRepository),
                notificationManager,
                liveEventsManager,
                builder.Services.BuildServiceProvider().GetRequiredService<ILogger<PlanManager>>()
            );
            builder.Services.AddSingleton<PlanManager>(planManager);

            BalanceCheckGate balanceCheckGate = new BalanceCheckGate();
            builder.Services.AddSingleton<BalanceCheckGate>(balanceCheckGate);

            CallAudioManager callAudioManager = new CallAudioManager(builder.Services.BuildServiceProvider().GetRequiredService<ILogger<CallAudioManager>>());
            builder.Services.AddSingleton<CallAudioManager>(callAudioManager);
            builder.Services.AddSingleton<CallListenManager>(new CallListenManager(
                callAudioManager,
                async id => await callSessionRepository.GetCallSessionById(id),
                callSessionRepository.AddLogToCallSession,
                builder.Services.BuildServiceProvider().GetRequiredService<ILogger<CallListenManager>>()
            ));

            PiperTTSService piperTTSService = new PiperTTSService(
                    builder.Services.BuildServiceProvider().GetRequiredService<ILogger<PiperTTSService>>(),
                    appConfig.GetValue("PiperTTS:DefaultVoice", PiperTTSService.DefaultVoice),
                    appConfig.GetValue("PiperTTS:DefaultLanguage", "en_US")
            );
            builder.Services.AddSingleton<ITTSService>(piperTTSService);
            await piperTTSService.Init(appConfig.GetValue("PiperTTS:DownloadMissingVoices", true));
            await new DefaultVoiceChange(builder.Services.BuildServiceProvider().GetRequiredService<ILogger<DefaultVoiceChange>>())
            {
                IsDone = () => appRepository.IsStepDone(DefaultVoiceChange.Step),
                SaveDone = () => appRepository.SaveStepDone(DefaultVoiceChange.Step),
                GetNumbersWithDefaultVoice = async () => (await phoneNumberRepository.GetPhoneNumbers()).Where(n => n.Recording.Announcement.IsEnabled && n.Recording.Announcement.Voice == null).Select(n => n.FriendlyName).ToList(),
                Notify = notificationManager.NotifyDefaultVoice
            }.Run(
                piperTTSService.GetVoices().Select(v => v.Id).ToList(),
                appConfig.GetValue("PiperTTS:DefaultVoice", PiperTTSService.DefaultVoice),
                appConfig.GetValue("PiperTTS:DefaultLanguage", "en_US"),
                appManager.GetAppInformationData()?.IsInitalized == true
            );

            RecordingRepository recordingRepository = new RecordingRepository(
                MongoDatabaseConnectionString,
                MongoDatabaseName
            );
            builder.Services.AddSingleton<IRecordingStore>(recordingRepository);

            string recordingFolder = appConfig["Recordings:Folder"] is { Length: > 0 } folder ? folder : "Recordings";
            RecordingManager recordingManager = new RecordingManager(
                recordingRepository,
                new RecordingStorage(Path.Combine(builder.Environment.ContentRootPath, recordingFolder), builder.Environment.WebRootPath),
                callAudioManager,
                new RecordingAnnouncer(piperTTSService),
                liveEventsManager,
                builder.Services.BuildServiceProvider().GetRequiredService<ILogger<RecordingManager>>()
            )
            {
                GetNumbers = () => phoneNumberRepository.GetPhoneNumbers(),
                GetSettings = appSettingsManager.GetSettingsData,
                LoadCall = async id => await callSessionRepository.GetCallSessionById(id),
                AddCallLog = callSessionRepository.AddLogToCallSession,
                Notify = notificationManager.NotifyRecording
            };
            builder.Services.AddSingleton<RecordingManager>(recordingManager);
            await recordingManager.RepairOpenRecordings();

            HistoryManager historyManager = new HistoryManager(
                callSessionRepository,
                messageRepository,
                phoneNumberRepository,
                modemRepository,
                liveEventsManager,
                recordingManager,
                builder.Services.BuildServiceProvider().GetRequiredService<ILogger<HistoryManager>>()
            );
            builder.Services.AddSingleton<HistoryManager>(historyManager);

            builder.Services.AddSingleton<ApiNumberGuard>(new ApiNumberGuard(new ApiNumberLookup(callSessionRepository, messageRepository, phoneNumberRepository, recordingRepository)));
            builder.Services.AddSingleton<ApiNumberAccessFilter>();

            ApiKeyManager apiKeyManager = new ApiKeyManager(
                apiKeyRepository,
                phoneNumberRepository,
                builder.Services.BuildServiceProvider().GetRequiredService<ILogger<ApiKeyManager>>()
            );
            builder.Services.AddSingleton<ApiKeyManager>(apiKeyManager);

            UserManager userManager = new UserManager(
                userSessionRepository,
                userRepository
            );
            builder.Services.AddSingleton<UserManager>(userManager);

            QuectelVoiceBridgeOptions voiceBridgeOptions = appConfig.GetSection("QuectelVoiceBridge").Get<QuectelVoiceBridgeOptions>() ?? new QuectelVoiceBridgeOptions();
            AdbClient adbClient = new AdbClient(voiceBridgeOptions.AdbPath);
            AdbLink adbLink = new AdbLink(adbClient, builder.Services.BuildServiceProvider().GetRequiredService<ILogger<AdbLink>>());

            ModemPortsService modemPortsService = new ModemPortsService(
                builder.Services.BuildServiceProvider().GetRequiredService<ILogger<ModemPortsService>>(),
                modemRepository,
                modemLogsRepository,
                new QuectelVoiceBridge(
                    builder.Services.BuildServiceProvider().GetRequiredService<ILogger<QuectelVoiceBridge>>(),
                    voiceBridgeOptions,
                    adbClient,
                    adbLink
                ),
                appConfig.GetValue("ModemAudio:SampleRate", 8000),
                new QuectelKeyHelper(
                    builder.Services.BuildServiceProvider().GetRequiredService<ILogger<QuectelKeyHelper>>(),
                    voiceBridgeOptions,
                    adbClient,
                    adbLink
                )
            );
            builder.Services.AddSingleton<ModemPortsService>(modemPortsService);

            ModemPortsManager modemPortsManager = new ModemPortsManager(
                builder.Services.BuildServiceProvider().GetRequiredService<ILogger<ModemPortsManager>>(),
                modemPortsService
            );
            builder.Services.AddSingleton<ModemPortsManager>(modemPortsManager);

            TelemetryManager telemetryManager = new TelemetryManager(
                appConfig.GetSection("Telemetry").Get<TelemetryOptions>() ?? new TelemetryOptions(),
                AppVersion,
                builder.Services.BuildServiceProvider().GetRequiredService<IHttpClientFactory>(),
                builder.Services.BuildServiceProvider().GetRequiredService<ILogger<TelemetryManager>>()
            )
            {
                GetAppInformation = appManager.GetAppInformationData,
                SaveAppInformation = appManager.UpdateAppInformation,
                GetModemModels = () => Task.FromResult(modemPortsService.DetectedModemManagers.Values.Select(m => (string?)m.Information.Model).ToList()),
                CountPhoneNumbers = async () => (await phoneNumberRepository.GetPhoneNumbers()).Count
            };
            builder.Services.AddSingleton<TelemetryManager>(telemetryManager);

            PhoneNumberManager phoneNumberManager = new PhoneNumberManager(
                phoneNumberRepository,
                modemPortsManager,
                modemRepository,
                planRepository,
                liveEventsManager,
                piperTTSService,
                builder.Services.BuildServiceProvider().GetRequiredService<ILogger<PhoneNumberManager>>()
            );
            builder.Services.AddSingleton<PhoneNumberManager>(phoneNumberManager);

            ClientStreamConnectorService clientStreamConnectorService = new ClientStreamConnectorService(
                builder.Services.BuildServiceProvider().GetRequiredService<ILogger<ClientStreamConnectorService>>(),
                callSessionRepository
            );
            builder.Services.AddSingleton<ClientStreamConnectorService>(clientStreamConnectorService);

            AudioPlaybackService audioPlaybackService = new AudioPlaybackService(
                builder.Services.BuildServiceProvider().GetRequiredService<ILogger<AudioPlaybackService>>(),
                builder.Services.BuildServiceProvider().GetRequiredService<IHttpClientFactory>()
            );
            builder.Services.AddSingleton<AudioPlaybackService>(audioPlaybackService);

            ModemTelMLExecutorService modemTelMLExecutorService = new ModemTelMLExecutorService(
                builder.Services.BuildServiceProvider().GetRequiredService<ILogger<ModemTelMLExecutorService>>(),
                modemPortsManager,
                clientStreamConnectorService,
                callSessionRepository,
                piperTTSService,
                audioPlaybackService,
                webhookManager,
                recordingManager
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
                clientStreamConnectorService,
                planManager,
                balanceCheckGate,
                callAudioManager,
                recordingManager
            );
            builder.Services.AddSingleton<CallManager>(callManager);

            clientStreamConnectorService.SetDependencies(callManager);

            MessageManager messageManager = new MessageManager(
                messageRepository,
                phoneNumberManager,
                modemPortsManager,
                webhookManager,
                planManager,
                balanceCheckGate,
                builder.Services.BuildServiceProvider().GetRequiredService<ILogger<MessageManager>>()
            );
            builder.Services.AddSingleton<MessageManager>(messageManager);

            LongSmsReceiver longSmsReceiver = new LongSmsReceiver(
                longSmsRepository,
                messageManager.HandleIncomingMessage,
                (imei, message) => modemPortsManager.GetModemByIMEI(imei).modemManager?.ReportJoinedMessage(message),
                builder.Services.BuildServiceProvider().GetRequiredService<ILogger<LongSmsReceiver>>()
            );
            builder.Services.AddSingleton<LongSmsReceiver>(longSmsReceiver);

            PlanUsageTracker planUsageTracker = new PlanUsageTracker(
                planManager,
                callManager,
                callSessionRepository,
                messageRepository,
                usageLimitRepository,
                liveEventsManager,
                builder.Services.BuildServiceProvider().GetRequiredService<ILogger<PlanUsageTracker>>()
            );
            builder.Services.AddSingleton<PlanUsageTracker>(planUsageTracker);
            await planUsageTracker.Start();

            NetworkModeSwitcher networkModeSwitcher = new NetworkModeSwitcher(
                modemRepository,
                builder.Services.BuildServiceProvider().GetRequiredService<ILogger<NetworkModeSwitcher>>()
            );
            builder.Services.AddSingleton<NetworkModeSwitcher>(networkModeSwitcher);

            ModemManager modemManager = new ModemManager(
                modemRepository,
                modemLogsRepository,
                modemPortsManager,
                phoneNumberManager,
                callSessionRepository,
                callManager,
                liveEventsManager,
                balanceCheckGate,
                networkModeSwitcher
            );
            builder.Services.AddSingleton<ModemManager>(modemManager);

            ProxyManager proxyManager = new ProxyManager(
                proxyRepository,
                new ProxyModemSource(
                    modemRepository,
                    modemPortsManager,
                    balanceCheckGate,
                    adbClient,
                    adbLink,
                    builder.Services.BuildServiceProvider().GetRequiredService<ILogger<ProxyModemSource>>()
                ),
                planManager,
                liveEventsManager,
                builder.Services.BuildServiceProvider().GetRequiredService<ILogger<ProxyManager>>()
            );
            builder.Services.AddSingleton<ProxyManager>(proxyManager);
            builder.Services.AddHostedService(_ => proxyManager);

            BalanceCheckManager balanceCheckManager = new BalanceCheckManager(
                planManager,
                new PlanNumbers(phoneNumberRepository),
                balanceCheckGate,
                networkModeSwitcher,
                imei => modemPortsManager.GetModemByIMEI(imei).modemManager,
                async imei => (await callSessionRepository.GetActiveCallSessions()).Any(c => c.ModemIMEI == imei),
                async imei => await notificationManager.NotifyNetworkMode((await modemRepository.GetModemByIMEI(imei))?.FriendlyName ?? "A modem"),
                liveEventsManager,
                builder.Services.BuildServiceProvider().GetRequiredService<ILogger<BalanceCheckManager>>()
            );
            builder.Services.AddSingleton<BalanceCheckManager>(balanceCheckManager);

            builder.Services.AddSingleton<OverviewManager>();
            builder.Services.AddSingleton<DashboardSessionFilter>();
            builder.Services.AddHostedService<DashboardBackgroundService>();

            // Resolve Circular Dependencies
            modemPortsService.SetDependencies(phoneNumberManager, callManager, messageManager, liveEventsManager, networkModeSwitcher, callAudioManager, longSmsReceiver, new SmsInboxRepository(MongoDatabaseConnectionString, MongoDatabaseName), await appRepository.GetOrCreateSecret("SmsInboxKey"));

            // Init Swagger for API
            builder.Services.AddEndpointsApiExplorer();
            builder.Services.AddSwaggerGen(c =>
            {
                c.SwaggerDoc("v1", new OpenApiInfo
                {
                    Title = "ModemTel API",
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

            app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(30) });

            // Init API Middleware
            app.UseMiddleware<ApiKeyAuthMiddleware>();

            // Enable Swagger in all environments
            app.UseSwagger();
            app.UseSwaggerUI(c =>
            {
                c.SwaggerEndpoint("/swagger/v1/swagger.json", "ModemTel API v1");
                c.RoutePrefix = "api/v1/docs";

                if (!app.Environment.IsDevelopment())
                {
                    c.ConfigObject.AdditionalItems.Add("persistAuthorization", "true");
                }
            });
        }
    }
}
