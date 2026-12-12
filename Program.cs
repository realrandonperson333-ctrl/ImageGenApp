using ImageGenApp.Components;
using ImageGenApp.Services;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

// HttpClient voor de image-API's (beeldgeneratie kan even duren, dus ruime timeout)
builder.Services.AddHttpClient<ImageGenerationService>(client =>
{
    client.Timeout = TimeSpan.FromSeconds(180);
    client.DefaultRequestHeaders.UserAgent.ParseAdd("ImageGenApp/1.0");
});

var app = builder.Build();

app.UseStaticFiles();
app.UseAntiforgery();
app.MapStaticAssets();

app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

app.Run();
