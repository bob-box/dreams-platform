using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Authorization;
using Borderland.Dreams.Data;
using Borderland.Dreams.Models;
using Borderland.Dreams.Authorization;
using Borderland.Dreams.Authorization.Dream;
using Borderland.Dreams.Interfaces;
using Borderland.Dreams.Services;
using Borderland.Dreams.Middleware;
using Borderland.Dreams.Scheduling;
using Borderland.Dreams.Extensions;
using Borderland.Dreams.FilterAttributes;
using Borderland.Dreams.Utils;
using Borderland.Dreams.Mappers;
using Hangfire;
using Hangfire.InMemory;
using Hangfire.PostgreSql;
using Microsoft.Extensions.Options;
using Ganss.Xss;
using Resend;

var migrateOnly = args.Contains("--migrate-only", StringComparer.Ordinal);
var bootstrapProduction = args.Contains("--bootstrap-production", StringComparer.Ordinal);
if (migrateOnly && bootstrapProduction)
{
    throw new InvalidOperationException("Run --migrate-only and --bootstrap-production separately.");
}

var builder = WebApplication.CreateBuilder(args.Where(argument =>
    argument != "--migrate-only" && argument != "--bootstrap-production").ToArray());
if (bootstrapProduction && !builder.Environment.IsProduction())
{
    throw new InvalidOperationException("--bootstrap-production can only run in the Production environment.");
}

// Add services to the container.
var connectionString = builder.Configuration.GetConnectionString("DefaultConnection")
    ?? builder.Configuration["DATABASE_URL"]
    ?? throw new InvalidOperationException(
        "Set ConnectionStrings:DefaultConnection or DATABASE_URL to a PostgreSQL connection string.");
connectionString = PostgreSqlConnectionStringParser.Parse(connectionString);

builder.Services.AddHangfire(configuration =>
{
    configuration
        .SetDataCompatibilityLevel(CompatibilityLevel.Version_180)
        .UseSimpleAssemblyNameTypeSerializer()
        .UseRecommendedSerializerSettings();

    if (builder.Environment.IsEnvironment("Testing"))
        configuration.UseInMemoryStorage();
    else
        configuration.UsePostgreSqlStorage(options => options.UseNpgsqlConnection(connectionString));
});

builder.Services.AddDbContext<ApplicationDbContext>(options =>
{
    options.UseNpgsql(connectionString);
});
builder.Services.AddDatabaseDeveloperPageExceptionFilter();
builder.Services.AddMemoryCache();
builder.Services.AddHttpClient();
builder.Services.AddResend(options =>
    options.ApiToken = builder.Configuration["Resend:ApiKey"] ?? string.Empty);
builder.Services.AddControllersWithViews()
                .AddRazorRuntimeCompilation();
builder.Services.AddHttpContextAccessor();

builder.Services.AddDefaultIdentity<User>(options =>
{
    options.SignIn.RequireConfirmedAccount = true;
    options.User.RequireUniqueEmail = true;
    options.Password.RequireDigit = false;
    options.Password.RequireLowercase = false;
    options.Password.RequireNonAlphanumeric = false;
    options.Password.RequireUppercase = false;
    options.Password.RequiredLength = 6;
    options.Password.RequiredUniqueChars = 1;
})
    .AddRoles<IdentityRole>()
    .AddEntityFrameworkStores<ApplicationDbContext>();

builder.Services.AddMedskapaAuthentication(builder.Configuration);

builder.Services.AddRateLimiter(options =>
    options.AddPolicy<string, CommentPostingRateLimitPolicy>(CommentPostingRateLimitPolicy.Name));

// Configure time services and options.
builder.Services.Configure<TimeOptions>(builder.Configuration.GetSection("Time"));
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<IAppTime>(sp =>
{
    var timeProvider = sp.GetRequiredService<TimeProvider>();
    var options = sp.GetRequiredService<IOptions<TimeOptions>>().Value;

    return new AppTime(timeProvider, options);
});

// Application services.
builder.Services.AddScoped<IMapperFacade, MapperFacade>();
builder.Services.AddScoped<IDreamService, DreamService>();
builder.Services.AddScoped<IFavoriteDreamService, FavoriteDreamService>();
builder.Services.AddScoped<ICommentService, CommentService>();
builder.Services.AddScoped<IDreamFundingService, DreamFundingService>();
builder.Services.AddScoped<IUserService, UserService>();
builder.Services.AddScoped<IUserDataDeletionService, UserDataDeletionService>();
builder.Services.AddScoped<ICloudService, CloudService>();
builder.Services.AddScoped<IDreamApplicationFieldService, DreamApplicationFieldService>();
builder.Services.AddScoped<IAuditLogService, AuditLogService>();
builder.Services.AddScoped<ITagService, TagService>();
builder.Services.AddScoped<IFundingRoundService, FundingRoundService>();
builder.Services.AddScoped<TestDataService>();
builder.Services.AddScoped<ICloudNameResolver, CloudNameResolver>();
builder.Services.AddScoped<FundingRoundSchedulerService>();
builder.Services.AddScoped<IEmailSenderService, ResendEmailSender>();
builder.Services.AddScoped<EmailSendingService>();
builder.Services.AddScoped<IEmailManagementService, EmailManagementService>();
builder.Services.AddScoped<IMembershipCheckService, MembershipCheckService>();
builder.Services.AddSingleton<ICloudCache, CloudCache>();
builder.Services.AddSingleton(_ => new HtmlSanitizer());

builder.Services.AddHangfireServer(options =>
{
    if (builder.Environment.IsDevelopment())
    {
        options.WorkerCount = 1;
    }
});

// Authorization handlers.
// Services using Entity Framework must be registered for dependency injection using AddScoped.
// UserIsMainDreamer and UserIsCoDreamer uses ASP.NET Core Identity (UserManager), which is built on Entity Framework Core.
// Order matters here, first file are checked first
builder.Services.AddScoped<IAuthorizationHandler, UserIsMainDreamerAuthorizationHandler>();
builder.Services.AddScoped<IAuthorizationHandler, UserIsCoDreamerAuthorizationHandler>();
builder.Services.AddSingleton<IAuthorizationHandler, UserIsAdminAuthorizationHandler>();

builder.Services.AddRouting(options =>
{
    options.LowercaseUrls = true;
});

// during dev
var logStore = new InMemoryLogStore();
builder.Services.AddSingleton(logStore);
builder.Logging.AddProvider(new InMemoryLoggerProvider(logStore));

var app = builder.Build();

if (bootstrapProduction)
{
    await using var scope = app.Services.CreateAsyncScope();
    var dbContext = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
    await dbContext.Database.MigrateAsync();

    var created = await ProductionBootstrapper.CreateInitialAdminAsync(
        dbContext,
        scope.ServiceProvider.GetRequiredService<UserManager<User>>(),
        scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>(),
        builder.Configuration["ProductionBootstrap:AdminEmail"],
        builder.Configuration["ProductionBootstrap:AdminPassword"]);

    Console.WriteLine(created
        ? "Production bootstrap created the initial admin account."
        : "Production bootstrap found the initial admin account already configured.");
    return;
}

if (migrateOnly)
{
    await using var scope = app.Services.CreateAsyncScope();
    var dbContext = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
    await dbContext.Database.MigrateAsync();
    return;
}

app.UseRequestLocalization(new RequestLocalizationOptions
{
    DefaultRequestCulture = new Microsoft.AspNetCore.Localization.RequestCulture("sv-SE"),
    // Formatting numbers, dates, etc.
    SupportedCultures = [new("sv-SE")],
});
// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    app.UseMigrationsEndPoint();
    await using var scope = app.Services.CreateAsyncScope();
    var dbContext = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
    await dbContext.Database.MigrateAsync();
}
else
{
    app.UseExceptionHandler("/Home/Error");
    // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
    app.UseHsts();
}

app.UseHttpsRedirection();
app.UseStaticFiles();
app.UseRouting();

// When to use the CloudNameResolverMiddleware. 
// Seems to always be needed when adding a new controller
app.UseWhen(context =>
{
    var controller = context.Request.RouteValues["controller"]?.ToString();
    var area = context.Request.RouteValues["area"]?.ToString();
    return new[] { "Dream", "Cloud", "Info", "Comment" }.Contains(controller) || area == "Admin";
}, appBuilder =>
{
    // Custom middleware to resolve CloudName to CloudID. Must be placed after UseRouting to get route data.
    appBuilder.UseMiddleware<CloudNameResolverMiddleware>();
});

app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();

app.UseHangfireDashboard("/hangfire", new DashboardOptions
{
    Authorization = [new HangfireDashboardAuthorizationFilter()]
});

app.MapControllerRoute(
    name: "areas-within-a-cloud", // For example editing a cloud or its funding rounds
    pattern: "{cloudSlug:required}/{area:exists}/{controller:required}/{action=Index}/{id?}"
    );
app.MapControllerRoute(
    name: "areas-outside-of-cloud", // for example creating a new cloud
    pattern: "{area:exists}/{controller:required}/{action=Index}/{id?}"
    );
app.MapControllerRoute(
    name: "cloudSlug-dreams-group",
    pattern: "{cloudSlug:required}/{controller:required}/{action=Index}/{id?}"
    );

app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Home}/{action=Index}/{id?}"
    );
app.MapRazorPages();

app.Run();