using SmartPool.Infrastructure.Persistence.Repositories.Users;
using SmartPool.Infrastructure.Persistence.Repositories.Services;
using SmartPool.Infrastructure.Persistence.Repositories.Equipments;
using SmartPool.Infrastructure.Persistence.Repositories.Staff;
using SmartPool.Infrastructure.Persistence.Repositories.SwimClasses;
using SmartPool.Infrastructure.Persistence.Repositories.CoachApplications;
using SmartPool.Infrastructure.Persistence.Repositories.Tickets;
using SmartPool.Infrastructure.Persistence.Repositories.Vouchers;
using CloudinaryDotNet;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using SmartPool.Application.Interfaces.Repositories;
using SmartPool.Application.Interfaces.Services;
using SmartPool.Infrastructure.AttendanceQr;
using SmartPool.Application.Features.ManageServices.Payments;
using SmartPool.Application.Features.ManageStaffs.AttendanceQr;
using SmartPool.Infrastructure.Caching;
using SmartPool.Infrastructure.Persistence.DbContext;
using SmartPool.Infrastructure.Persistence.Repositories;
using SmartPool.Infrastructure.Persistence.Repositories.Payments;
using SmartPool.Infrastructure.Persistence.Repositories.Roles;
using SmartPool.Infrastructure.Services;
using SmartPool.Infrastructure.Storages;
using StackExchange.Redis;
using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.DataProtection;
using SmartPool.Infrastructure.Cameras;
using System.Security.Cryptography.X509Certificates;


namespace SmartPool.Infrastructure
{
    /// <summary>
    /// Extension method đăng ký toàn bộ services của tầng Infrastructure.
    /// Mỗi thành viên thêm service của mình vào đây, KHÔNG sửa Program.cs.
    /// </summary>
    public static class DependencyInjection
    {
        public static IServiceCollection AddInfrastructureServices(
            this IServiceCollection services,
            IConfiguration configuration)
        {
            services.Configure<CameraOptions>(configuration.GetSection("CameraSettings"));
            services.AddOptions<CameraOptions>().Validate<Microsoft.Extensions.Hosting.IHostEnvironment>((camera, host) =>
                !camera.AllowedEndpoints.Any(endpoint => endpoint.Simulator) ||
                host.EnvironmentName is "Development" or "Testing",
                "Camera simulator chỉ được phép trong Development/Testing.").ValidateOnStart();
            var keyRingPath = configuration["CameraSettings:KeyRingPath"] ?? Path.Combine(AppContext.BaseDirectory, "camera-keys");
            var protection = services.AddDataProtection().SetApplicationName("SmartPool.Camera")
                .PersistKeysToFileSystem(new DirectoryInfo(keyRingPath));
            if (OperatingSystem.IsWindows()) protection.ProtectKeysWithDpapi();
            else if (!string.IsNullOrWhiteSpace(configuration["CameraSettings:KeyEncryptionCertificatePath"]))
                protection.ProtectKeysWithCertificate(new X509Certificate2(configuration["CameraSettings:KeyEncryptionCertificatePath"]!, configuration["CameraSettings:KeyEncryptionCertificatePassword"]));
            else if (configuration.GetSection("CameraSettings:AllowedEndpoints").GetChildren().Any())
                throw new InvalidOperationException("Camera key encryption requires a certificate on this operating system.");
            services.AddSingleton<CameraAddressPolicy>();
            services.AddSingleton<ICameraFrameDecoder, CameraFrameDecoder>();
            services.AddSingleton<CameraService>();
            services.AddSingleton<ICameraService>(provider => provider.GetRequiredService<CameraService>());
            services.AddHostedService<CameraSupervisor>();
            services.AddSingleton<CameraStreamService>();
            services.AddSingleton<ICameraStreamService>(provider => provider.GetRequiredService<CameraStreamService>());
            services.AddHostedService(provider => provider.GetRequiredService<CameraStreamService>());

            // Database — Entity Framework Core + PostgreSQL (Npgsql)
            services.AddDbContext<SmartPoolDbContext>(options =>
                options.UseNpgsql(
                    configuration.GetConnectionString("DefaultConnection"),
                    b => b.MigrationsAssembly(typeof(SmartPoolDbContext).Assembly.FullName)));

            // JWT Authentication
            var jwtSecret = configuration["JwtSettings:SecretKey"]
                ?? throw new InvalidOperationException("JwtSettings:SecretKey is not configured.");

            services
                .AddAuthentication(options =>
                {
                    options.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
                    options.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
                })
                .AddJwtBearer(options =>
                {
                    options.TokenValidationParameters = new TokenValidationParameters
                    {
                        ValidateIssuerSigningKey = true,
                        IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtSecret)),
                        ValidateIssuer = true,
                        ValidIssuer = configuration["JwtSettings:Issuer"],
                        ValidateAudience = true,
                        ValidAudience = configuration["JwtSettings:Audience"],
                        ValidateLifetime = true,
                        ClockSkew = TimeSpan.Zero, // Không cho phép trễ giờ
                    };

                    // Cho phép SignalR gửi token qua query string
                    options.Events = new JwtBearerEvents
                    {
                        OnMessageReceived = context =>
                        {
                            var accessToken = context.Request.Query["access_token"];
                            var path = context.HttpContext.Request.Path;
                            if (!string.IsNullOrEmpty(accessToken) && path.StartsWithSegments("/hubs"))
                                context.Token = accessToken;
                            return Task.CompletedTask;
                        },
                        OnTokenValidated = async context =>
                        {
                            var userIdValue = context.Principal?.FindFirstValue(ClaimTypes.NameIdentifier);
                            var tokenRoles = context.Principal?.FindAll(ClaimTypes.Role)
                                .Select(claim => claim.Value).ToArray() ?? [];
                            var passwordVersion = context.Principal?.FindFirstValue(AccessTokenService.PasswordVersionClaim);
                            if (!Guid.TryParse(userIdValue, out var userId) || userId == Guid.Empty ||
                                tokenRoles.Length == 0 || string.IsNullOrWhiteSpace(passwordVersion))
                            {
                                context.Fail("Token identity is invalid.");
                                return;
                            }

                            var validator = context.HttpContext.RequestServices
                                .GetRequiredService<IAccessTokenService>();
                            var purpose = context.Principal?.FindFirstValue("purpose");
                            var current = purpose == "password_change"
                                ? await validator.IsPasswordChangeCurrentAsync(userId, tokenRoles, passwordVersion,
                                    context.HttpContext.RequestAborted)
                                : purpose is null && await validator.IsCurrentRolesAsync(userId, tokenRoles, passwordVersion,
                                    context.HttpContext.RequestAborted);
                            if (!current)
                                context.Fail("Account role, status or password changed.");
                        }
                    };
                });

            // Redis Distributed Cache
            services.AddStackExchangeRedisCache(options =>
            {
                options.Configuration = configuration.GetConnectionString("Redis");
                options.InstanceName = "SmartPool:";
            });
            services.AddSingleton<IConnectionMultiplexer>(_ => ConnectionMultiplexer.Connect(
                ConfigurationOptions.Parse(configuration.GetConnectionString("Redis") ?? throw new InvalidOperationException("Redis is not configured."))));
            services.AddOptions<StaffAttendanceQrSettings>()
                .Bind(configuration.GetSection(StaffAttendanceQrSettings.SectionName))
                .Validate(settings => settings.IsValid(), "StaffAttendanceQr settings must be positive.")
                .ValidateOnStart();
            services.AddScoped<IRegistrationOtpStore, RegistrationOtpStore>();
            services.AddScoped<IPasswordResetStore, PasswordResetStore>();

            // Cloudinary — lưu trữ ảnh
            // Pass credentials as fields instead of interpolating a URI. Reserved
            // characters must not turn SDK initialization into URI parsing failure.
            var cloudinaryAccount = new Account(configuration["CloudinarySettings:CloudName"],
                configuration["CloudinarySettings:ApiKey"], configuration["CloudinarySettings:ApiSecret"]);
            services.AddSingleton(new Cloudinary(cloudinaryAccount) { Api = { Secure = true } });
            services.AddScoped<IStorageService, CloudinaryStorageService>();
            services.Configure<StaffOnboarding.StaffOnboardingOptions>(configuration.GetSection("StaffOnboarding"));
            services.AddScoped<StaffOnboarding.StaffOnboardingServices>();
            services.AddHostedService<StaffOnboarding.StaffScheduleDeliveryWorker>();
            services.AddHostedService<StaffOnboarding.OperationalTaskMaterializerWorker>();
            services.AddHostedService<ClassSessionAutoCompletionWorker>();

            // Email — Brevo HTTP API (nếu có EmailSettings:BrevoApiKey) hoặc MailKit SMTP
            services.AddHttpClient<IEmailService, EmailService>(client =>
            {
                client.Timeout = TimeSpan.FromSeconds(15);
            });
            services.AddSingleton<IEmailHistoryStore, EmailHistoryStore>();

            // Password hashing — ASP.NET Core Identity (salt và hash do PasswordHasher quản lý)
            services.AddScoped<IPasswordHasher, PasswordHasherService>();
            services.AddSingleton<ITempPasswordGenerator, TempPasswordGenerator>();
            services.AddScoped<ICompanyEmailGenerator, CompanyEmailGenerator>();

            // Access token generation for login
            services.AddScoped<IAccessTokenService, AccessTokenService>();
            services.AddScoped<IStaffContractAccessPolicy, StaffContractAccessPolicy>();
            services.AddScoped<StaffContractLifecycle>();
            services.AddHostedService<StaffContractLifecycleWorker>();
            services.AddScoped<IUserRoleMembershipService, UserRoleMembershipService>();
            services.AddScoped<IRefreshTokenService, RefreshTokenService>();
            services.AddScoped<IGoogleIdTokenVerifier, GoogleIdTokenVerifier>();

            // Identity of the authenticated caller in the current HTTP request
            services.AddHttpContextAccessor();
            services.AddScoped<ICurrentUser, CurrentUser>();
            services.AddScoped<IRolePermissionReader, RolePermissionReader>();

            // SignalR — real-time notifications
            services.AddSignalR();
            services.AddScoped<INotificationService, SignalRNotificationService>();

            // Cache Service wrapper
            services.AddScoped<ICacheService, RedisCacheService>();
            services.AddScoped<IStaffAttendanceSessionStore, RedisStaffAttendanceSessionStore>();

            // Operations
            services.AddScoped<IUserOperations, UserOperations>();
            services.AddScoped<IRolePermissionOperations, RolePermissionOperations>();
            services.AddScoped<ServiceOperations>();
            services.AddScoped<IServiceOperations>(provider => provider.GetRequiredService<ServiceOperations>());
            services.Configure<SePayOptions>(configuration.GetSection(SePayOptions.SectionName));
            services.AddScoped<IEquipmentOperations, EquipmentOperations>();
            services.AddScoped<IStaffOperations, StaffOperations>();
            services.AddScoped<ISwimClassOperations, SwimClassOperations>();
            services.AddScoped<ICoachApplicationOperations, CoachApplicationOperations>();
            services.AddScoped<IPoolAccessOperations, PoolAccessOperations>();
            services.AddScoped<IVoucherOperations, VoucherOperations>();
            services.AddScoped<ITicketTypeOperations, SmartPool.Infrastructure.Persistence.Repositories.Tickets.TicketTypeOperations>();
            services.AddScoped<ITicketOrderOperations, SmartPool.Infrastructure.Persistence.Repositories.Tickets.TicketOrderOperations>();
            services.AddScoped<IPaymentOperations, SmartPool.Infrastructure.Persistence.Repositories.Payments.PaymentOperations>();
            services.AddScoped<IOrderPaymentOperations, SmartPool.Infrastructure.Persistence.Repositories.Payments.OrderPaymentOperations>();
            services.AddScoped<SmartPool.Application.Interfaces.Repositories.IWaterQualityOperations, SmartPool.Infrastructure.Persistence.Repositories.WaterQuality.WaterQualityOperations>();
            services.AddScoped<IReportOperations, SmartPool.Infrastructure.Persistence.Repositories.Reports.ReportOperations>();
            services.AddScoped<ISafetyAlertOperations, SmartPool.Infrastructure.Persistence.Repositories.SafetyMonitoring.SafetyAlertOperations>();
            services.AddScoped<ISafetyIncidentReader, SmartPool.Infrastructure.Persistence.Repositories.SafetyMonitoring.SafetyIncidentReader>();
            services.AddScoped<IDailyInspectionOperations, SmartPool.Infrastructure.Persistence.Repositories.Equipments.DailyInspectionOperations>();
            services.AddScoped<INotificationOperations, SmartPool.Infrastructure.Persistence.Repositories.Notifications.NotificationOperations>();
            services.AddHostedService<ExpiredOnlineOrderWorker>();
            services.AddHostedService<ExpiredRentalPaymentWorker>();
            services.AddHostedService<InspectionSafetyReminderWorker>();

            // Giám sát an toàn — camera AI, cảnh báo, snapshot.
            // Options: MonitoringOptions (camera/worker ffmpeg/Python), RiskOptions (ngưỡng RiskDecisionEngine).
            services.Configure<SmartPool.Infrastructure.SafetyMonitoring.MonitoringOptions>(configuration.GetSection("SafetyMonitoring"));
            services.Configure<SmartPool.Application.Features.SafetyMonitoring.RiskOptions>(configuration.GetSection("SafetyMonitoring:Risk"));
            services.AddSingleton<SmartPool.Infrastructure.SafetyMonitoring.MonitoringFiles>();
            services.AddSingleton<SmartPool.Infrastructure.SafetyMonitoring.AlertSnapshotQueue>();
            // State trong bộ nhớ chia sẻ giữa worker AI LIVE và nguồn WebRTC AI (phải là instance duy nhất).
            services.AddSingleton<SmartPool.Infrastructure.SafetyMonitoring.CameraAnalysisState>();
            services.AddSingleton<SmartPool.Infrastructure.SafetyMonitoring.CameraDiagnostics>();
            services.AddSingleton<SmartPool.Application.Interfaces.Services.ICameraFrameSource, SmartPool.Infrastructure.SafetyMonitoring.CameraFrameSource>();
            services.AddScoped<SmartPool.Application.Features.SafetyMonitoring.ICameraAnalysisReader>(provider => provider.GetRequiredService<SmartPool.Infrastructure.SafetyMonitoring.CameraAnalysisState>());
            services.AddScoped<SmartPool.Application.Features.SafetyMonitoring.IMonitoringRepository, SmartPool.Infrastructure.Persistence.Repositories.MonitoringRepository>();
            services.AddScoped<SmartPool.Application.Features.ManageEquipments.Queries.GetCameraList.ICameraListRepository, SmartPool.Infrastructure.Persistence.Repositories.Equipments.CameraListRepository>();
            // Ngưỡng cảnh báo AI có thể chỉnh từ giao diện (bảng single-row), áp nóng lên instance RiskOptions dùng chung.
            services.AddSingleton<SmartPool.Application.Features.SafetyMonitoring.IRiskThresholds, SmartPool.Infrastructure.SafetyMonitoring.RiskThresholds>();
            services.AddHostedService<SmartPool.Infrastructure.SafetyMonitoring.SafetyThresholdsBootstrap>();
            // BackgroundService: khi SafetyMonitoring:Enabled=false (mặc định) các worker chỉ chạy vòng lặp rảnh,
            // không chạm DB hay khởi động Python/FFmpeg nên an toàn cho test tích hợp không cấu hình native.
            services.AddHostedService<SmartPool.Infrastructure.SafetyMonitoring.CameraAnalysisBroadcastWorker>();
            // Host stops in reverse registration order: stop producers, drain
            // staging, then stop uploads so accepted frames can still progress.
            services.AddHostedService<SmartPool.Infrastructure.SafetyMonitoring.SnapshotUploadWorker>();
            services.AddHostedService<SmartPool.Infrastructure.SafetyMonitoring.AlertSnapshotStagingWorker>();//ghi nhận snapshot từ camera, lưu tạm vào staging folder
            services.AddHostedService<SmartPool.Infrastructure.SafetyMonitoring.LiveMonitoringWorker>();
            services.AddHostedService<SmartPool.Infrastructure.SafetyMonitoring.AlertExpiryWorker>();
            services.AddHostedService<TicketExpiryReminderWorker>();
            // Lịch trực bể đồng bộ trực tiếp từ Lịch làm việc (employee_shifts) do Admin phân công,
            // không tự sinh bản ghi giả qua PoolDutyAutoAssignWorker.

            return services;
        }
    }
}
