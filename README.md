# Mijn Image Generator (Blazor)

[![Made with pollinations.ai](https://raw.githubusercontent.com/pollinations/pollinations/main/packages/ui/src/brand/badge-made-with.svg)](https://pollinations.ai/?ref=badge)


Een eigen app die plaatjes maakt via een online AI-dienst. Het zware werk gebeurt op hun servers,
dus je laptop hoeft niet krachtig te zijn. Gemaakte afbeeldingen worden opgeslagen in
`wwwroot/generated` en verschijnen in de galerij.

## 1. Vereisten
- .NET SDK (8 of hoger). Check met: `dotnet --version`
- Heb je .NET 9 of 10? Verander dan in `ImageGenApp.csproj` de regel
  `<TargetFramework>net8.0</TargetFramework>` naar `net9.0` of `net10.0`.

## 2. Starten
Open een terminal in deze map en run:

```
dotnet run
```

Ga daarna naar http://localhost:5080. Je kunt het project ook openen in Visual Studio of Rider.

**Pollinations** werkt meteen, zonder account. Zonder sleutel kun je ongeveer 1 plaatje per 15 seconden maken.

## 3. (Optioneel) Hugging Face instellen, voor betere kwaliteit
1. Maak een gratis account op https://huggingface.co
2. Ga naar **Settings → Access Tokens → Create new token** en kies type **Fine-grained**.
   Vink **"Make calls to Inference Providers"** aan.
3. Zet de token veilig in je project, dus NIET in appsettings.json:

```
dotnet user-secrets set "HuggingFace:Token" "hf_jouwtokenhier"
```

4. Start de app opnieuw en kies "Hugging Face" in het menu.

Hugging Face geeft je elke maand een klein beetje gratis tegoed. Is dat op, dan krijg je een melding.

## 4. (Optioneel) Pollinations-sleutel, voor minder wachten
Maak een gratis sleutel op https://enter.pollinations.ai en zet hem zo in je project:

```
dotnet user-secrets set "Pollinations:ApiKey" "jouw_sleutel"
```

## Ander model kiezen
Het model staat in `appsettings.json` (`HuggingFace:Model`). Krijg je de melding "model niet beschikbaar",
zoek dan op https://huggingface.co/models?pipeline_tag=text-to-image&inference_provider=hf-inference
een model dat de "HF Inference API" ondersteunt, en zet de naam daar neer.

## Projectstructuur
| Bestand | Wat doet het |
|---|---|
| `Program.cs` | Start de app en registreert de service |
| `Services/ImageGenerationService.cs` | Praat met de API's en slaat plaatjes op |
| `Components/Pages/Home.razor` | De pagina: prompt, knoppen, resultaat en galerij |
| `wwwroot/app.css` | De opmaak |

## Veiligheid
- Je tokens staan in user-secrets, buiten je projectmap. Ze komen dus niet per ongeluk op GitHub.
- De API-aanroepen gebeuren op de server (Blazor Server), dus je token komt nooit in de browser.
