using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace ImageGenApp.Services;

public enum ImageProvider
{
    Pollinations,
    HuggingFace
}

public record GeneratedImage(string FileName, string Url, string Prompt, DateTime CreatedAt);

/// <summary>Een Pollinations-beeldmodel. AcceptsImage = kan een invoerafbeelding gebruiken (beeld → beeld).</summary>
public record PollinationsModel(string Name, bool AcceptsImage);

/// <summary>
/// Stuurt een prompt naar een online image-API, slaat het resultaat op in wwwroot/generated
/// en geeft de galerij terug. De API-sleutels blijven op de server (nooit in de browser).
/// </summary>
public class ImageGenerationService
{
    private static readonly string[] ImageExtensions = [".jpg", ".jpeg", ".png", ".webp"];

    private readonly HttpClient _http;
    private readonly IConfiguration _config;
    private readonly string _folder;

    public ImageGenerationService(HttpClient http, IConfiguration config, IWebHostEnvironment env)
    {
        _http = http;
        _config = config;
        _folder = Path.Combine(env.WebRootPath, "generated");
        Directory.CreateDirectory(_folder);
    }

    // Gedeeld tussen alle instanties, zodat de modellenlijst maar één keer wordt opgehaald
    private static List<PollinationsModel>? _pollinationsModels;

    public bool HasHuggingFaceToken => !string.IsNullOrWhiteSpace(_config["HuggingFace:Token"]);

    public async Task<GeneratedImage> GenerateAsync(
        string prompt, ImageProvider provider, int width, int height, int? seed,
        string? model = null, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(prompt))
            throw new InvalidOperationException("Typ eerst een prompt.");

        int seedValue = seed ?? Random.Shared.Next(1, int.MaxValue);

        var (bytes, contentType) = provider switch
        {
            ImageProvider.Pollinations => await FromPollinationsAsync(prompt, width, height, seedValue, model, ct),
            ImageProvider.HuggingFace => await FromHuggingFaceAsync(prompt, width, height, seedValue, ct),
            _ => throw new ArgumentOutOfRangeException(nameof(provider))
        };

        return await SaveAsync(bytes, contentType, prompt, ct);
    }

    // ---------- Beeld → beeld (Pollinations, API-sleutel nodig) ----------
    public async Task<GeneratedImage> EditImageAsync(
        string prompt, byte[] inputImage, string inputContentType, string model, int? seed,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(prompt))
            throw new InvalidOperationException("Beschrijf wat er aan de afbeelding moet veranderen.");

        string? key = _config["Pollinations:ApiKey"];
        if (string.IsNullOrWhiteSpace(key))
            throw new InvalidOperationException(
                "Beeld → beeld werkt alleen met een (gratis) Pollinations-sleutel. Zie stap 4 in de README.");

        string ext = inputContentType switch
        {
            var c when c.Contains("png") => ".png",
            var c when c.Contains("webp") => ".webp",
            _ => ".jpg"
        };

        // Het formulier handmatig opbouwen zoals een browser/curl dat doet:
        // boundary zonder aanhalingstekens, namen mét aanhalingstekens en geen "filename*".
        // De standaardvorm van .NET wordt door sommige servers niet geaccepteerd.
        string boundary = "----ImageGenApp" + Guid.NewGuid().ToString("N");
        using var form = new MultipartFormDataContent(boundary);
        form.Headers.Remove("Content-Type");
        form.Headers.TryAddWithoutValidation("Content-Type", $"multipart/form-data; boundary={boundary}");

        var file = new ByteArrayContent(inputImage);
        file.Headers.ContentType = new MediaTypeHeaderValue(inputContentType);
        file.Headers.ContentDisposition = new ContentDispositionHeaderValue("form-data")
        {
            Name = "\"image\"",
            FileName = $"\"input{ext}\""
        };
        form.Add(file);

        AddField(form, "prompt", prompt);
        AddField(form, "model", model);
        AddField(form, "response_format", "b64_json");
        if (seed is not null) AddField(form, "seed", seed.Value.ToString());

        using var request = new HttpRequestMessage(HttpMethod.Post, "https://gen.pollinations.ai/v1/images/edits");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        request.Content = form;

        using var response = await _http.SendAsync(request, ct);
        var (bytes, contentType) = await ReadImagesApiResponseAsync(response, "Pollinations (beeld → beeld)", ct);
        return await SaveAsync(bytes, contentType, "[beeld → beeld] " + prompt, ct);
    }

    private static void AddField(MultipartFormDataContent form, string name, string value)
    {
        var content = new StringContent(value);
        content.Headers.ContentType = null; // gewone tekstvelden hebben geen Content-Type nodig
        content.Headers.ContentDisposition = new ContentDispositionHeaderValue("form-data")
        {
            Name = $"\"{name}\""
        };
        form.Add(content);
    }

    /// <summary>Leest een afbeelding uit de galerij, om als invoer voor beeld → beeld te gebruiken.</summary>
    public async Task<(byte[] Bytes, string ContentType)> ReadGalleryImageAsync(GeneratedImage image, CancellationToken ct = default)
    {
        string path = Path.Combine(_folder, Path.GetFileName(image.FileName));
        byte[] bytes = await File.ReadAllBytesAsync(path, ct);
        return (bytes, DetectImageType(bytes));
    }

    private async Task<GeneratedImage> SaveAsync(byte[] bytes, string contentType, string prompt, CancellationToken ct)
    {
        string ext = contentType switch
        {
            var c when c.Contains("png") => ".png",
            var c when c.Contains("webp") => ".webp",
            _ => ".jpg"
        };

        var now = DateTime.Now;
        string name = $"{now:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..6]}";
        string fileName = name + ext;

        await File.WriteAllBytesAsync(Path.Combine(_folder, fileName), bytes, ct);
        await File.WriteAllTextAsync(Path.Combine(_folder, name + ".txt"), prompt, ct);

        return new GeneratedImage(fileName, $"generated/{fileName}", prompt, now);
    }

    // ---------- Pollinations: werkt zonder account ----------
    private async Task<(byte[] Bytes, string ContentType)> FromPollinationsAsync(
        string prompt, int width, int height, int seed, string? chosenModel, CancellationToken ct)
    {
        string encoded = Uri.EscapeDataString(prompt);
        string model = Uri.EscapeDataString(
            string.IsNullOrWhiteSpace(chosenModel) ? _config["Pollinations:Model"] ?? "flux" : chosenModel);
        string? key = _config["Pollinations:ApiKey"];

        // Zonder sleutel: oude, anonieme endpoint (langzamer, ca. 1 verzoek per 15 sec).
        // Met (gratis) sleutel van enter.pollinations.ai: nieuwe endpoint, minder limieten.
        string url = string.IsNullOrWhiteSpace(key)
            ? $"https://image.pollinations.ai/prompt/{encoded}?width={width}&height={height}&seed={seed}&model={model}&nologo=true"
            : $"https://gen.pollinations.ai/image/{encoded}?width={width}&height={height}&seed={seed}&model={model}&key={Uri.EscapeDataString(key)}";

        using var response = await _http.GetAsync(url, ct);
        return await ReadImageAsync(response, "Pollinations", ct);
    }

    /// <summary>
    /// Haalt de actuele lijst met beeldmodellen op bij Pollinations (video-modellen worden overgeslagen).
    /// Lukt dat niet, dan valt hij terug op het model uit appsettings.json.
    /// </summary>
    public async Task<List<PollinationsModel>> GetPollinationsModelsAsync(CancellationToken ct = default)
    {
        if (_pollinationsModels is not null) return _pollinationsModels;

        string? key = _config["Pollinations:ApiKey"];
        string url = string.IsNullOrWhiteSpace(key)
            ? "https://image.pollinations.ai/models"
            : "https://gen.pollinations.ai/image/models";

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            if (!string.IsNullOrWhiteSpace(key))
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);

            using var response = await _http.SendAsync(request, ct);
            response.EnsureSuccessStatusCode();

            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            var models = new List<PollinationsModel>();

            foreach (var el in doc.RootElement.EnumerateArray())
            {
                if (el.ValueKind == JsonValueKind.String)
                {
                    string n0 = el.GetString()!;
                    models.Add(new PollinationsModel(n0, n0.Contains("kontext") || n0.Contains("gptimage")));
                }
                else if (el.ValueKind == JsonValueKind.Object)
                {
                    // Sla modellen over die alleen video maken
                    if (el.TryGetProperty("output_modalities", out var outputs) &&
                        outputs.ValueKind == JsonValueKind.Array &&
                        !outputs.EnumerateArray().Any(o => o.ValueKind == JsonValueKind.String && o.GetString() == "image"))
                        continue;

                    string? name =
                        el.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() :
                        el.TryGetProperty("id", out var i) && i.ValueKind == JsonValueKind.String ? i.GetString() :
                        null;

                    bool acceptsImage =
                        el.TryGetProperty("input_modalities", out var inputs) &&
                        inputs.ValueKind == JsonValueKind.Array &&
                        inputs.EnumerateArray().Any(o => o.ValueKind == JsonValueKind.String && o.GetString() == "image");

                    if (!string.IsNullOrWhiteSpace(name)) models.Add(new PollinationsModel(name, acceptsImage));
                }
            }

            if (models.Count > 0)
            {
                _pollinationsModels = models.DistinctBy(m => m.Name).ToList();
                return _pollinationsModels;
            }
        }
        catch
        {
            // Geen lijst? Dan gewoon het standaardmodel gebruiken.
        }

        return [new PollinationsModel(_config["Pollinations:Model"] ?? "flux", false), new PollinationsModel("kontext", true)];
    }

    // ---------- Hugging Face: gratis account + token nodig ----------
    private async Task<(byte[] Bytes, string ContentType)> FromHuggingFaceAsync(
        string prompt, int width, int height, int seed, CancellationToken ct)
    {
        string? token = _config["HuggingFace:Token"];
        if (string.IsNullOrWhiteSpace(token))
            throw new InvalidOperationException(
                "Er is nog geen Hugging Face-token ingesteld. Zie stap 3 in de README.");

        string model = _config["HuggingFace:Model"] ?? "black-forest-labs/FLUX.1-schnell";
        string provider = _config["HuggingFace:Provider"] ?? "auto";

        // Oude route: alleen nog voor modellen die HF zelf draait
        if (provider == "hf-inference")
        {
            using var hfRequest = new HttpRequestMessage(HttpMethod.Post,
                $"https://router.huggingface.co/hf-inference/models/{model}");
            hfRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            hfRequest.Content = JsonContent.Create(new
            {
                inputs = prompt,
                parameters = new { width, height, seed }
            });

            using var hfResponse = await _http.SendAsync(hfRequest, ct);
            return await ReadImageAsync(hfResponse, "Hugging Face", ct);
        }

        // Centrale HF-router (OpenAI-achtige API). De router kiest zelf een partner,
        // of je dwingt er een af met "model:provider" (bv. ...:fal-ai).
        string routedModel = provider == "auto" ? model : $"{model}:{provider}";

        using var request = new HttpRequestMessage(HttpMethod.Post,
            "https://router.huggingface.co/v1/images/generations");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Content = JsonContent.Create(new
        {
            model = routedModel,
            prompt,
            width,
            height,
            seed,
            steps = 4,
            n = 1,
            response_format = "base64"
        });

        using var response = await _http.SendAsync(request, ct);
        return await ReadImagesApiResponseAsync(response, $"Hugging Face ({provider})", ct);
    }

    /// <summary>Leest een OpenAI-achtig antwoord: { data: [ { b64_json | url } ] }.</summary>
    private async Task<(byte[] Bytes, string ContentType)> ReadImagesApiResponseAsync(
        HttpResponseMessage response, string service, CancellationToken ct)
    {
        if (!response.IsSuccessStatusCode)
            await ReadImageAsync(response, service, ct); // gooit een nette foutmelding

        var result = await response.Content.ReadFromJsonAsync<ImagesResponse>(cancellationToken: ct);
        var first = result?.data?.FirstOrDefault();

        if (!string.IsNullOrEmpty(first?.b64_json))
        {
            byte[] bytes = Convert.FromBase64String(first.b64_json);
            return (bytes, DetectImageType(bytes));
        }

        if (!string.IsNullOrEmpty(first?.url))
        {
            using var imgResponse = await _http.GetAsync(first.url, ct);
            return await ReadImageAsync(imgResponse, service, ct);
        }

        throw new InvalidOperationException($"{service}: geen afbeelding in het antwoord.");
    }

    private record ImagesResponse(List<ImageData>? data);
    private record ImageData(string? b64_json, string? url);

    private static string DetectImageType(byte[] b) =>
        b.Length > 4 && b[0] == 0x89 && b[1] == 0x50 ? "image/png" :
        b.Length > 12 && b[8] == 0x57 && b[9] == 0x45 && b[10] == 0x42 && b[11] == 0x50 ? "image/webp" :
        "image/jpeg";

    private static async Task<(byte[] Bytes, string ContentType)> ReadImageAsync(
        HttpResponseMessage response, string service, CancellationToken ct)
    {
        string contentType = response.Content.Headers.ContentType?.MediaType ?? "";

        if (!response.IsSuccessStatusCode || !contentType.StartsWith("image/"))
        {
            string body = await response.Content.ReadAsStringAsync(ct);
            if (body.Length > 300) body = body[..300] + "...";

            string reason = response.StatusCode switch
            {
                HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden =>
                    "je sleutel/token klopt niet of heeft geen rechten.",
                HttpStatusCode.PaymentRequired =>
                    "je gratis tegoed voor deze maand is op.",
                HttpStatusCode.UnprocessableEntity =>
                    "je prompt of afbeelding is geweigerd door de contentfilter van de dienst. Pas hem aan.",
                HttpStatusCode.TooManyRequests =>
                    "te veel verzoeken achter elkaar. Wacht even en probeer opnieuw.",
                HttpStatusCode.NotFound or HttpStatusCode.ServiceUnavailable =>
                    "dit model is nu niet beschikbaar. Probeer later opnieuw of kies een ander model.",
                _ => $"onverwacht antwoord ({(int)response.StatusCode})."
            };

            throw new InvalidOperationException($"{service}: {reason} Details: {body}");
        }

        byte[] bytes = await response.Content.ReadAsByteArrayAsync(ct);
        return (bytes, contentType);
    }

    // ---------- Galerij ----------
    public List<GeneratedImage> LoadGallery()
    {
        return Directory.EnumerateFiles(_folder)
            .Where(f => ImageExtensions.Contains(Path.GetExtension(f).ToLowerInvariant()))
            .Select(f =>
            {
                string fileName = Path.GetFileName(f);
                string txt = Path.ChangeExtension(f, ".txt");
                string prompt = File.Exists(txt) ? File.ReadAllText(txt) : "";
                return new GeneratedImage(fileName, $"generated/{fileName}", prompt, File.GetCreationTime(f));
            })
            .OrderByDescending(i => i.FileName)
            .ToList();
    }

    public void Delete(GeneratedImage image)
    {
        // Alleen de bestandsnaam gebruiken, zodat er nooit buiten de map verwijderd kan worden
        string path = Path.Combine(_folder, Path.GetFileName(image.FileName));
        if (File.Exists(path)) File.Delete(path);

        string txt = Path.ChangeExtension(path, ".txt");
        if (File.Exists(txt)) File.Delete(txt);
    }
}
