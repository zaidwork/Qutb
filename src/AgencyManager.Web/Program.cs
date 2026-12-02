using AgencyManager.Core.Interfaces;
using AgencyManager.Infrastructure.Data;
using AgencyManager.Infrastructure.Services;
using AgencyManager.Shared.Services;
using AgencyManager.Web.Components;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

// Database connection (موحد مع %LocalAppData%\VividPulse\agency_system.db)
var dbPath = DatabasePathResolver.ResolveCanonicalDatabasePath(builder.Environment.ContentRootPath);

builder.Services.AddDbContextFactory<AppDbContext>(options =>
    options.UseSqlite($"Data Source={dbPath}")
           .AddInterceptors(new SqliteDurabilityHelper.DurabilityConnectionInterceptor()));
builder.Services.AddScoped(sp => sp.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContext());

// Services
builder.Services.AddSingleton(new SecurityStorageOptions { SqliteDbPath = dbPath });
builder.Services.AddSingleton<ISecurityService, SecurityService>();
builder.Services.AddSingleton<SecurityAuditService>();
builder.Services.AddSingleton<TeamAuthService>();
builder.Services.AddSingleton<SystemLockNotifier>();
builder.Services.AddSingleton<IDesktopToastService, NoopDesktopToastService>();
builder.Services.AddSingleton<IBiometricAuthService, UnavailableBiometricAuthService>();
builder.Services.AddSingleton<IAppShutdownService, NoopAppShutdownService>();
builder.Services.AddSingleton<IFileShellService, NoopFileShellService>();
builder.Services.AddSingleton<DocumentArchiveNotifier>();
builder.Services.AddScoped<DocumentArchiveService>();
builder.Services.AddSingleton<GitHubAutoUpdateService>();
builder.Services.AddScoped<AdminPinService>();
builder.Services.AddScoped<ContractService>();
builder.Services.AddScoped<BackupService>();
builder.Services.AddScoped<PdfReportService>();
builder.Services.AddScoped<ClientPortalExportService>();
builder.Services.AddSingleton<SupabaseCloudService>();
builder.Services.AddSingleton<DynamicExtensionNotifier>();
builder.Services.AddScoped<AgencyDynamicExtensionService>();
builder.Services.AddScoped<ZaidAiService>();
builder.Services.AddScoped<AppState>();

var app = builder.Build();

// التهيئة التلقائية لقاعدة البيانات وبذر البيانات الأولية
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    var sec = scope.ServiceProvider.GetRequiredService<ISecurityService>();
    DbInitializer.Initialize(db, sec);
}

// Configure the HTTP request pipeline.
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    app.UseHsts();
}

app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
app.UseHttpsRedirection();
app.UseAntiforgery();

app.UseStaticFiles();

app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

app.Lifetime.ApplicationStopping.Register(() => SqliteDurabilityHelper.CheckpointWal(dbPath, truncate: true));

app.Run();
