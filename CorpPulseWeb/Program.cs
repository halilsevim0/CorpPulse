using CorpPulseWeb.Data;
using CorpPulseWeb.Services;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.
builder.Services.AddControllersWithViews();

var connectionString = builder.Configuration.GetConnectionString("DefaultConnection")
    ?? throw new InvalidOperationException("Connection string 'DefaultConnection' not found.");
builder.Services.AddDbContext<CorpPulseContext>(options => options.UseSqlServer(connectionString));

// AI executive summary. The API key is read from user-secrets (Anthropic:ApiKey) or the
// ANTHROPIC_API_KEY env var - never from appsettings.json, which gets committed to git.
builder.Services.AddMemoryCache();
builder.Services.Configure<AnthropicOptions>(builder.Configuration.GetSection(AnthropicOptions.SectionName));
builder.Services.AddSingleton<IExecutiveSummaryService, ExecutiveSummaryService>();
builder.Services.AddSingleton<IDashboardExcelExporter, DashboardExcelExporter>();   // stateless

// Live Excel copies of the data-entry tables: a queue (singleton) + a background worker.
builder.Services.Configure<ExcelSyncOptions>(builder.Configuration.GetSection(ExcelSyncOptions.SectionName));
builder.Services.AddSingleton<IExcelSync, ExcelSync>();
builder.Services.AddHostedService<ExcelSyncWorker>();

var app = builder.Build();

// Fixed Turkish culture for every request: forms accept "1250,50" and dates show as 05.12.2026,
// whatever the server machine's own culture is.
var trCulture = new System.Globalization.CultureInfo("tr-TR");
app.UseRequestLocalization(new Microsoft.AspNetCore.Builder.RequestLocalizationOptions
{
    DefaultRequestCulture = new Microsoft.AspNetCore.Localization.RequestCulture(trCulture),
    SupportedCultures = [trCulture],
    SupportedUICultures = [trCulture]
});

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
    pattern: "{controller=Dashboard}/{action=Index}/{id?}");

app.Run();
