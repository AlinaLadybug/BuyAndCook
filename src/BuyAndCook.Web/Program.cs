using BuyAndCook.Application.Abstractions;
using BuyAndCook.Web.Api;
using BuyAndCook.Application.Models.Metro;
using BuyAndCook.Application.Services;
using BuyAndCook.Infrastructure.Integrations;
using BuyAndCook.Infrastructure.Services;
using BuyAndCook.Web.Components;
using BuyAndCook.Web.Data;
using BuyAndCook.Web.Import;
using BuyAndCook.Web.Services;
using BuyAndCook.Web.Silpo;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Server.Circuits;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Identity;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents()
    // A field's event carries its text twice: the default 32 KB drops the connection on a long paste.
    .AddHubOptions(options => options.MaximumReceiveMessageSize = 128 * 1024);

builder.Services.AddSingleton<IRecipeDataSource, WebRecipeDataSource>();
builder.Services.AddSingleton<RecipeDataService>();
builder.Services.AddSingleton<IRecipeProvider>(sp => sp.GetRequiredService<RecipeDataService>());
builder.Services.AddSingleton<IMenuProvider>(sp => sp.GetRequiredService<RecipeDataService>());
builder.Services.AddSingleton<ShoppingListGenerator>();

builder.Services.AddScoped<IExternalLinkService, WebExternalLinkService>();
builder.Services.AddScoped<IClipboardService, WebClipboardService>();
builder.Services.AddSingleton<IDatabasePathProvider, WebDatabasePathProvider>();
builder.Services.AddAppDatabase();
builder.Services.AddSingleton<UserStore>();
builder.Services.AddSingleton<RecipeLibrary>();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<RecipePageFetcher>();
// Invented pages for the tests, in Development only: the fetcher itself refuses local addresses.
if (builder.Environment.IsDevelopment() && builder.Configuration.GetValue<bool>("RecipeImport:UseStub"))
{
    builder.Services.AddSingleton<IRecipePageSource, StubRecipePageSource>();
}
else
{
    builder.Services.AddSingleton<IRecipePageSource>(sp => sp.GetRequiredService<RecipePageFetcher>());
}

builder.Services.AddSingleton<IGroceryProvider, MetroGroceryProvider>();
builder.Services.AddSingleton<IGroceryProviderRegistry, GroceryProviderRegistry>();

var metroSettings = builder.Configuration.GetSection("MetroApi").Get<MetroApiSettings>() ?? new MetroApiSettings();
builder.Services.AddSingleton(metroSettings);

var silpoSettings = builder.Configuration.GetSection("SilpoMcp").Get<SilpoMcpSettings>() ?? new SilpoMcpSettings();
silpoSettings.UseStub &= builder.Environment.IsDevelopment();
builder.Services.AddSingleton(silpoSettings);
builder.Services.AddDataProtection().SetApplicationName("BuyAndCook").PersistKeysToDbContext<AppDbContext>();
builder.AddApi();
builder.Services.AddAuthentication().AddIdentityCookies();
builder.AddSocialSignIn();
var identity = builder.Services.AddIdentityCore<IdentityUser>(options =>
    {
        options.User.RequireUniqueEmail = true;
        // Length only: composition rules made sign-up fail for ordinary passwords.
        options.Password.RequiredLength = 8;
        options.Password.RequireDigit = false;
        options.Password.RequireLowercase = false;
        options.Password.RequireUppercase = false;
        options.Password.RequireNonAlphanumeric = false;
    })
    .AddEntityFrameworkStores<AppDbContext>()
    .AddSignInManager()
    .AddApiEndpoints();
identity.AddPasswordReset(builder, silpoSettings.PublicUrl);
// How long an old cookie or open page lives on after a password reset; the default is 30 minutes.
builder.Services.Configure<SecurityStampValidatorOptions>(options => options.ValidationInterval = StampAuthenticationStateProvider.Interval);
builder.Services.AddScoped<AuthenticationStateProvider, StampAuthenticationStateProvider>();
builder.Services.AddScoped<CircuitRevocation>();
builder.Services.AddScoped<CircuitHandler>(sp => sp.GetRequiredService<CircuitRevocation>());
builder.Services.ConfigureApplicationCookie(options =>
{
    options.Cookie.Name = "buyandcook-user";
    options.ExpireTimeSpan = TimeSpan.FromDays(90);
    options.LoginPath = "/login";
    // The error page reads no data: with the database down, checking the account would break it too.
    options.Events.OnValidatePrincipal = context => context.HttpContext.Features.Get<IExceptionHandlerFeature>() == null
        ? SecurityStampValidator.ValidatePrincipalAsync(context)
        : Task.CompletedTask;
});
builder.Services.AddAuthorization();
builder.Services.AddCascadingAuthenticationState();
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
app.Services.InitializeDatabase();

// Configure the HTTP request pipeline.
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
    app.UseHsts();
    app.UseHttpsRedirection();
}
app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
// The error page is read with GET: a re-executed POST would fail the antiforgery check there.
app.Use((context, next) =>
{
    if (context.Features.Get<IStatusCodeReExecuteFeature>() != null)
    {
        context.Request.Method = HttpMethods.Get;
    }

    return next(context);
});
app.UseApi();

app.UseAuthentication();
app.UseAuthorization();
app.UseAntiforgery();

app.MapStaticAssets();
app.MapAccount();
app.MapPasswordReset();
app.MapEmailChange();
app.MapMenuCalendar();
app.MapApi(silpoSettings.UseStub);
app.MapSilpoSignIn(silpoSettings.UseStub);
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

app.Run();
