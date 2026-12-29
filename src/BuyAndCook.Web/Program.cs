using BuyAndCook.Application.Abstractions;
using BuyAndCook.Application.Models.Metro;
using BuyAndCook.Application.Services;
using BuyAndCook.Infrastructure.Integrations;
using BuyAndCook.Infrastructure.Persistence;
using BuyAndCook.Infrastructure.Services;
using BuyAndCook.Web.Components;
using BuyAndCook.Web.Services;
using BuyAndCook.Web.Silpo;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

builder.Services.AddSingleton<IRecipeDataSource, WebRecipeDataSource>();
builder.Services.AddSingleton<IRecipeProvider, RecipeDataService>();
builder.Services.AddSingleton<ShoppingListGenerator>();

builder.Services.AddScoped<IExternalLinkService, WebExternalLinkService>();
builder.Services.AddScoped<IClipboardService, WebClipboardService>();
builder.Services.AddSingleton<IDatabasePathProvider, WebDatabasePathProvider>();
builder.Services.AddSingleton<SqliteConnectionFactory>();
builder.Services.AddSingleton<IMealPlanRepository, SqliteMealPlanRepository>();
builder.Services.AddSingleton<IIngredientMappingRepository, SqliteIngredientMappingRepository>();

builder.Services.AddSingleton<IGroceryProvider, MetroGroceryProvider>();
builder.Services.AddSingleton<IGroceryProviderRegistry, GroceryProviderRegistry>();

var metroSettings = builder.Configuration.GetSection("MetroApi").Get<MetroApiSettings>() ?? new MetroApiSettings();
builder.Services.AddSingleton(metroSettings);

var silpoSettings = builder.Configuration.GetSection("SilpoMcp").Get<SilpoMcpSettings>() ?? new SilpoMcpSettings();
silpoSettings.UseStub &= builder.Environment.IsDevelopment();
builder.Services.AddSingleton(silpoSettings);
builder.Services.AddDataProtection().SetApplicationName("BuyAndCook");
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(options =>
{
    options.Cookie.Name = "buyandcook-user";
    options.ExpireTimeSpan = TimeSpan.FromDays(90);
});
builder.Services.AddSingleton<SilpoTokenStore>();
builder.Services.AddSingleton(sp => new SilpoOAuth(new HttpClient(), silpoSettings, sp.GetRequiredService<SilpoTokenStore>()));
if (silpoSettings.UseStub)
{
    builder.Services.AddSingleton<ISilpoMcp, StubSilpoMcp>();
}
else
{
    builder.Services.AddSingleton<ISilpoMcp>(sp => new SilpoMcp(new HttpClient(), silpoSettings, sp.GetRequiredService<SilpoOAuth>()));
}

builder.Services.AddSingleton<SilpoShop>();

builder.Services.AddSingleton<MetroApiClient>(sp =>
    new MetroApiClient(new HttpClient(), sp.GetRequiredService<MetroApiSettings>()));
builder.Services.AddSingleton<IMetroCartService>(sp => sp.GetRequiredService<MetroApiClient>());

var app = builder.Build();

// Configure the HTTP request pipeline.
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
    app.UseHsts();
    app.UseHttpsRedirection();
}
app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);

app.UseAuthentication();
app.UseAntiforgery();

app.MapStaticAssets();
app.MapSilpoSignIn(silpoSettings.UseStub);
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

app.Run();
