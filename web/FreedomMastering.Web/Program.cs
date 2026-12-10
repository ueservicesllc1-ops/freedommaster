using System.Text.Json;
using FreedomMastering.Web;

// Load local .env file if present (never overrides existing Railway/OS env vars)
var envPath = Path.Combine(Directory.GetCurrentDirectory(), ".env");
if (File.Exists(envPath))
{
    foreach (var rawLine in File.ReadAllLines(envPath))
    {
        var line = rawLine.Trim();
        if (line.Length == 0 || line.StartsWith('#')) continue;
        var eq = line.IndexOf('=');
        if (eq <= 0) continue;
        var k = line[..eq].Trim();
        var v = line[(eq + 1)..].Trim();
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable(k)))
            Environment.SetEnvironmentVariable(k, v);
    }
}

// Utility mode: dotnet run -- --gen-keys (generates a fresh ECDSA P-256 keypair for production)
if (args.Contains("--gen-keys", StringComparer.OrdinalIgnoreCase))
{
    var (priv, pub) = LicenseCrypto.GenerateKeyPair();
    Console.WriteLine($"LICENSE_PRIVATE_KEY={priv}");
    Console.WriteLine($"LICENSE_PUBLIC_KEY={pub}");
    return;
}

var builder = WebApplication.CreateBuilder(args);

// Railway injects PORT env var
var port = Environment.GetEnvironmentVariable("PORT");
if (!string.IsNullOrWhiteSpace(port))
    builder.WebHost.UseUrls($"http://0.0.0.0:{port}");

builder.Services.AddCors(o => o.AddDefaultPolicy(p => p.AllowAnyOrigin().AllowAnyHeader().AllowAnyMethod()));

var app = builder.Build();
app.UseCors();
app.UseDefaultFiles();
app.UseStaticFiles();

// Load or auto-generate persistent dev keypair (in production set LICENSE_PRIVATE_KEY env var on Railway!)
var localKeyFile = Path.Combine(Directory.GetCurrentDirectory(), "data", "signing_key.json");
var keyFile = File.Exists(localKeyFile)
    ? localKeyFile
    : Path.Combine(AppContext.BaseDirectory, "data", "signing_key.json");
string privateKey = Environment.GetEnvironmentVariable("LICENSE_PRIVATE_KEY") ?? "";
string publicKey = Environment.GetEnvironmentVariable("LICENSE_PUBLIC_KEY") ?? "";

if (string.IsNullOrWhiteSpace(privateKey))
{
    Directory.CreateDirectory(Path.GetDirectoryName(keyFile)!);
    if (File.Exists(keyFile))
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(keyFile));
        privateKey = doc.RootElement.GetProperty("privateKey").GetString()!;
        publicKey = doc.RootElement.GetProperty("publicKey").GetString()!;
    }
    else
    {
        (privateKey, publicKey) = LicenseCrypto.GenerateKeyPair();
        File.WriteAllText(keyFile, JsonSerializer.Serialize(new { privateKey, publicKey }, new JsonSerializerOptions { WriteIndented = true }));
    }
}

var db = new LicenseDb(Environment.GetEnvironmentVariable("DATABASE_URL"));
var stripeSecret = Environment.GetEnvironmentVariable("STRIPE_SECRET_KEY") ?? "";
var stripeWebhookSecret = Environment.GetEnvironmentVariable("STRIPE_WEBHOOK_SECRET") ?? "";
var stripePriceMonthly = Environment.GetEnvironmentVariable("STRIPE_PRICE_MONTHLY") ?? "price_1Ukxb4Id1DsVBhR7IrtBmuXA";
var stripePriceAnnual = Environment.GetEnvironmentVariable("STRIPE_PRICE_ANNUAL") ?? "price_1Ukxb4Id1DsVBhR7npyUWfGR";
var adminSecret = Environment.GetEnvironmentVariable("ADMIN_SECRET") ?? "change-me-admin-secret";
var downloadUrl = Environment.GetEnvironmentVariable("DOWNLOAD_URL") ?? "/api/download/windows";
var offlineGraceDays = int.TryParse(Environment.GetEnvironmentVariable("OFFLINE_GRACE_DAYS"), out var gd) ? gd : 30;

Console.WriteLine($"[FreedomMastering.Web] DB={db.EngineName} | Stripe={(string.IsNullOrWhiteSpace(stripeSecret) ? "DEMO_MODE" : "LIVE/TEST")} | PublicKey={publicKey[..16]}...");

// ---------- Health & Public Config ----------
app.MapGet("/api/health", () => Results.Ok(new
{
    ok = true,
    db = db.EngineName,
    stripeConfigured = !string.IsNullOrWhiteSpace(stripeSecret),
    priceMonthlyUsd = 5.99,
    priceAnnualUsd = 49.99,
    downloadUrl,
    publicKey,
}));

// ---------- Direct Installer Download ----------
app.MapGet("/api/download/windows", () =>
{
    var external = Environment.GetEnvironmentVariable("DOWNLOAD_URL");
    if (!string.IsNullOrWhiteSpace(external) && external.StartsWith("http", StringComparison.OrdinalIgnoreCase))
        return Results.Redirect(external);

    // Local fallback: serve compiled Setup.exe directly if present in ../dist/installer
    var candidates = new[]
    {
        Path.Combine(AppContext.BaseDirectory, "downloads", "FreedomMastering-Setup-1.0.0-win-x64.exe"),
        Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), "..", "..", "dist", "installer", "FreedomMastering-Setup-1.0.0-win-x64.exe")),
    };
    var file = candidates.FirstOrDefault(File.Exists);
    if (file is null)
        return Results.NotFound(new { error = "Instalador aún no subido. Configura DOWNLOAD_URL en Railway." });

    return Results.File(file, "application/octet-stream", "FreedomMastering-Setup-1.0.0-win-x64.exe");
});

// ---------- Stripe Checkout (Monthly $5.99/mo or Annual $49.99/yr) ----------
app.MapPost("/api/checkout", async (HttpContext ctx, CheckoutRequest req) =>
{
    var origin = $"{ctx.Request.Scheme}://{ctx.Request.Host}";
    var email = req.Email?.Trim() ?? "";
    var isMonthly = string.Equals(req.Plan, "monthly", StringComparison.OrdinalIgnoreCase);
    var planLabel = isMonthly ? "Pro Mensual ($5.99/mes)" : "Pro Anual ($49.99/año)";
    var priceId = isMonthly ? stripePriceMonthly : stripePriceAnnual;

    // If Stripe key is not yet configured, allow local demo checkout so the user can test end-to-end immediately!
    if (string.IsNullOrWhiteSpace(stripeSecret))
    {
        var demoSessionId = "demo_" + Guid.NewGuid().ToString("N")[..16];
        var lic = db.CreateOrGetByStripeSession(string.IsNullOrWhiteSpace(email) ? "cliente@demo.com" : email, planLabel, 2, demoSessionId);
        return Results.Ok(new
        {
            demo = true,
            checkoutUrl = $"{origin}/success.html?session_id={Uri.EscapeDataString(demoSessionId)}",
            licenseKey = lic.LicenseKey,
        });
    }

    var (sessionId, checkoutUrl) = await StripeService.CreateSubscriptionCheckoutAsync(
        stripeSecret,
        priceId,
        planLabel,
        email,
        successUrl: $"{origin}/success.html?session_id={{CHECKOUT_SESSION_ID}}",
        cancelUrl: $"{origin}/#pricing");

    return Results.Ok(new { demo = false, sessionId, checkoutUrl });
});

// ---------- Stripe Webhook (generates unique license key on payment & revokes on cancel) ----------
app.MapPost("/api/stripe/webhook", async (HttpContext ctx) =>
{
    using var reader = new StreamReader(ctx.Request.Body);
    var payload = await reader.ReadToEndAsync();
    var sigHeader = ctx.Request.Headers["Stripe-Signature"].FirstOrDefault();

    if (!string.IsNullOrWhiteSpace(stripeWebhookSecret) &&
        !StripeService.VerifyWebhookSignature(payload, sigHeader, stripeWebhookSecret))
    {
        return Results.BadRequest(new { error = "Invalid Stripe signature" });
    }

    using var doc = JsonDocument.Parse(payload);
    var root = doc.RootElement;
    var eventType = root.GetProperty("type").GetString();
    var obj = root.GetProperty("data").GetProperty("object");

    if (eventType == "checkout.session.completed")
    {
        var sessionId = obj.GetProperty("id").GetString()!;
        var subId = obj.TryGetProperty("subscription", out var subEl) && subEl.ValueKind == JsonValueKind.String ? subEl.GetString() : null;
        var plan = obj.TryGetProperty("metadata", out var meta) && meta.TryGetProperty("plan", out var pm) ? pm.GetString() ?? "Pro" : "Pro";
        var email = obj.TryGetProperty("customer_details", out var cd) && cd.TryGetProperty("email", out var em)
            ? em.GetString() ?? "customer@freedommastering.com"
            : (obj.TryGetProperty("customer_email", out var ce) ? ce.GetString() ?? "customer@freedommastering.com" : "customer@freedommastering.com");

        var lic = db.CreateOrGetByStripeSession(email, plan, maxDevices: 2, sessionId, subId);
        Console.WriteLine($"[Stripe] License created: {lic.LicenseKey} ({plan}) for {lic.Email} (sub {subId})");
    }
    else if (eventType is "customer.subscription.deleted" or "invoice.payment_failed")
    {
        var subId = eventType == "customer.subscription.deleted"
            ? (obj.TryGetProperty("id", out var idEl) ? idEl.GetString() : null)
            : (obj.TryGetProperty("subscription", out var subEl) ? subEl.GetString() : null);
        if (!string.IsNullOrWhiteSpace(subId))
        {
            db.UpdateStatusBySubscription(subId, eventType == "customer.subscription.deleted" ? "canceled" : "past_due");
            Console.WriteLine($"[Stripe] Subscription {subId} marked {eventType}");
        }
    }
    else if (eventType == "invoice.paid")
    {
        var subId = obj.TryGetProperty("subscription", out var subEl) && subEl.ValueKind == JsonValueKind.String ? subEl.GetString() : null;
        if (!string.IsNullOrWhiteSpace(subId))
            db.UpdateStatusBySubscription(subId, "active");
    }

    return Results.Ok(new { received = true });
});

// ---------- Success page lookup by Stripe session_id ----------
app.MapGet("/api/order/{sessionId}", (string sessionId) =>
{
    var lic = db.GetByStripeSession(sessionId);
    if (lic is null) return Results.NotFound(new { error = "Procesando pago… recarga en unos segundos." });
    return Results.Ok(new
    {
        licenseKey = lic.LicenseKey,
        email = lic.Email,
        plan = lic.Plan,
        maxDevices = lic.MaxDevices,
        downloadUrl,
    });
});

// ---------- Desktop App: Activate License (Hardware ID + Seat Limit + ECDSA Token) ----------
app.MapPost("/api/licenses/activate", (ActivateRequest req) =>
{
    if (string.IsNullOrWhiteSpace(req.LicenseKey) || string.IsNullOrWhiteSpace(req.MachineId))
        return Results.BadRequest(new { error = "LicenseKey y MachineId son obligatorios." });

    var lic = db.GetByKey(req.LicenseKey);
    if (lic is null)
        return Results.NotFound(new { error = "Llave de licencia no encontrada. Verifica que esté bien escrita." });
    if (!string.Equals(lic.Status, "active", StringComparison.OrdinalIgnoreCase))
        return Results.Json(new { error = $"Esta licencia no está activa ({lic.Status})." }, statusCode: 403);

    var activations = db.GetActivations(lic.LicenseKey);
    var alreadyOnThisPc = activations.Any(a => string.Equals(a.MachineId, req.MachineId, StringComparison.OrdinalIgnoreCase));

    if (!alreadyOnThisPc && activations.Count >= lic.MaxDevices)
    {
        return Results.Json(new
        {
            error = $"Límite de equipos alcanzado ({activations.Count}/{lic.MaxDevices}). Desactiva una PC en el Portal de Clientes o adquiere otra licencia.",
            activeDevices = activations.Count,
            maxDevices = lic.MaxDevices,
        }, statusCode: 403);
    }

    db.UpsertActivation(lic.LicenseKey, req.MachineId, req.MachineName ?? "Windows PC");
    var now = DateTimeOffset.UtcNow;
    var payload = new SignedLicensePayload(
        lic.LicenseKey, req.MachineId, lic.Email, lic.Plan, lic.MaxDevices,
        now, now.AddDays(offlineGraceDays));
    var token = LicenseCrypto.Sign(payload, privateKey);

    var updatedCount = alreadyOnThisPc ? activations.Count : activations.Count + 1;
    return Results.Ok(new
    {
        activated = true,
        licenseKey = lic.LicenseKey,
        email = lic.Email,
        plan = lic.Plan,
        activeDevices = updatedCount,
        maxDevices = lic.MaxDevices,
        token,
    });
});

// ---------- Desktop App: Silent Re-Validation ----------
app.MapPost("/api/licenses/validate", (ValidateRequest req) =>
{
    var lic = db.GetByKey(req.LicenseKey ?? "");
    if (lic is null || !string.Equals(lic.Status, "active", StringComparison.OrdinalIgnoreCase))
        return Results.Json(new { valid = false, error = "Licencia revocada o inválida." }, statusCode: 403);

    var activations = db.GetActivations(lic.LicenseKey);
    var current = activations.FirstOrDefault(a => string.Equals(a.MachineId, req.MachineId, StringComparison.OrdinalIgnoreCase));
    if (current is null)
        return Results.Json(new { valid = false, error = "Este equipo fue desactivado remotamente." }, statusCode: 403);

    db.UpsertActivation(lic.LicenseKey, req.MachineId!, current.MachineName);
    var now = DateTimeOffset.UtcNow;
    var payload = new SignedLicensePayload(
        lic.LicenseKey, req.MachineId!, lic.Email, lic.Plan, lic.MaxDevices,
        now, now.AddDays(offlineGraceDays));
    var token = LicenseCrypto.Sign(payload, privateKey);

    return Results.Ok(new { valid = true, token, activeDevices = activations.Count, maxDevices = lic.MaxDevices });
});

// ---------- Desktop App & Customer Portal: Deactivate a PC ----------
app.MapPost("/api/licenses/deactivate", (DeactivateRequest req) =>
{
    if (string.IsNullOrWhiteSpace(req.LicenseKey) || string.IsNullOrWhiteSpace(req.MachineId))
        return Results.BadRequest(new { error = "Faltan LicenseKey o MachineId." });

    var removed = db.RemoveActivation(req.LicenseKey, req.MachineId);
    return Results.Ok(new { deactivated = removed });
});

// ---------- Customer Portal: View License & Active PCs ----------
app.MapGet("/api/portal/license/{licenseKey}", (string licenseKey) =>
{
    var lic = db.GetByKey(licenseKey);
    if (lic is null) return Results.NotFound(new { error = "Llave no encontrada." });
    var acts = db.GetActivations(lic.LicenseKey);
    return Results.Ok(new
    {
        licenseKey = lic.LicenseKey,
        email = lic.Email,
        plan = lic.Plan,
        status = lic.Status,
        maxDevices = lic.MaxDevices,
        devices = acts.Select(a => new
        {
            machineId = a.MachineId,
            machineName = a.MachineName,
            activatedAt = a.ActivatedAt,
            lastSeenAt = a.LastSeenAt,
        }),
    });
});

// ---------- Admin: Manual Key Generation (protected by X-Admin-Secret) ----------
app.MapPost("/api/admin/generate-key", (HttpContext ctx, AdminGenerateRequest req) =>
{
    var secret = ctx.Request.Headers["X-Admin-Secret"].FirstOrDefault();
    if (string.IsNullOrWhiteSpace(secret) || secret != adminSecret)
        return Results.Unauthorized();

    var lic = db.CreateOrGetByStripeSession(
        string.IsNullOrWhiteSpace(req.Email) ? "vip@freedommastering.com" : req.Email,
        string.IsNullOrWhiteSpace(req.Plan) ? "Pro" : req.Plan,
        Math.Clamp(req.MaxDevices <= 0 ? 2 : req.MaxDevices, 1, 20),
        stripeSessionId: null);

    return Results.Ok(lic);
});

// ---------- Free Lyrics Transcription (Gemini Free / Groq Whisper / OpenAI Whisper) ----------
app.MapPost("/api/chords/transcribe", async (HttpContext ctx) =>
{
    var groqKey = Environment.GetEnvironmentVariable("GROQ_API_KEY") ?? "";
    var geminiKey = Environment.GetEnvironmentVariable("GEMINI_API_KEY") ?? "";
    var openaiKey = Environment.GetEnvironmentVariable("OPENAI_API_KEY") ?? "";

    if (string.IsNullOrWhiteSpace(groqKey) && string.IsNullOrWhiteSpace(geminiKey) && string.IsNullOrWhiteSpace(openaiKey))
    {
        return Results.Ok(new
        {
            configured = false,
            error = "Agrega GEMINI_API_KEY (gratis en aistudio.google.com/apikey) o GROQ_API_KEY en Railway Variables para transcripción automática, o pega la letra manualmente abajo.",
        });
    }

    if (!ctx.Request.HasFormContentType)
        return Results.BadRequest(new { error = "Se requiere multipart/form-data con el archivo de audio." });

    var form = await ctx.Request.ReadFormAsync();
    var file = form.Files.GetFile("file");
    if (file is null || file.Length == 0)
        return Results.BadRequest(new { error = "No se recibió ningún archivo de audio." });
    if (file.Length > 25 * 1024 * 1024)
        return Results.BadRequest(new { error = "El archivo excede 25 MB." });

    var lang = form["language"].FirstOrDefault();

    // Option 1: Google Gemini Free API (works everywhere with a Google account!)
    if (!string.IsNullOrWhiteSpace(geminiKey) && string.IsNullOrWhiteSpace(groqKey))
    {
        await using var ms = new MemoryStream();
        await file.CopyToAsync(ms);
        var b64 = Convert.ToBase64String(ms.ToArray());
        var mime = string.IsNullOrWhiteSpace(file.ContentType) ? "audio/wav" : file.ContentType;
        var langHint = lang == "es" ? "en español" : (lang == "en" ? "en inglés" : "en el idioma original");

        var geminiBody = new
        {
            contents = new[]
            {
                new
                {
                    parts = new object[]
                    {
                        new { inline_data = new { mime_type = mime, data = b64 } },
                        new { text = $"Eres un transcriptor musical profesional (estilo LaCuerda.net y Chordify). Escucha atentamente esta canción completa {langHint}: identifica la tonalidad, el BPM, TODOS los acordes reales en cifrado americano (ej. C, G, Am, F, Dm, E7, Bm, etc.) con sus tiempos exactos en segundos, y transcribe cada línea de la letra cantada colocando los acordes entre corchetes justo antes de la sílaba donde cambia el acorde (formato ChordPro, ej. '[F]Cuando te [G]busco en mi [Am]corazón'). Devuelve SOLO un JSON válido sin markdown con este formato exacto: {{\"key\":\"C Mayor\",\"bpm\":120,\"chords\":[{{\"start\":0.0,\"end\":4.0,\"chord\":\"C\"}}],\"segments\":[{{\"start\":12.5,\"end\":16.2,\"text\":\"Cuando te busco en mi corazón\",\"chordPro\":\"[F]Cuando te [G]busco en mi [Am]corazón\"}}]}}." },
                    },
                },
            },
            generationConfig = new { responseMimeType = "application/json", temperature = 0.1 },
        };

        using var gHttp = new HttpClient { Timeout = TimeSpan.FromSeconds(120) };
        var cleanKey = geminiKey.Trim();
        var payloadStr = JsonSerializer.Serialize(geminiBody);
        string? gText = null;
        string usedModel = "gemini-3-flash-preview";
        int lastStatus = 500;

        foreach (var modelName in new[] { "gemini-3-flash-preview", "gemini-flash-latest", "gemini-3.1-flash-lite-preview" })
        {
            var url = $"https://generativelanguage.googleapis.com/v1beta/models/{modelName}:generateContent?key={Uri.EscapeDataString(cleanKey)}";
            using var gReq = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = new StringContent(payloadStr, System.Text.Encoding.UTF8, "application/json"),
            };
            using var gRes = await gHttp.SendAsync(gReq);
            lastStatus = (int)gRes.StatusCode;
            gText = await gRes.Content.ReadAsStringAsync();
            if (gRes.IsSuccessStatusCode) { usedModel = modelName; break; }
            if (lastStatus is not (503 or 404 or 429)) break;
        }

        if (lastStatus < 200 || lastStatus >= 300 || string.IsNullOrWhiteSpace(gText))
        {
            return Results.Ok(new
            {
                configured = false,
                error = $"Gemini no disponible ({lastStatus}) — usando Whisper local gratis en tu navegador.",
            });
        }

        using var gDoc = JsonDocument.Parse(gText);
        var rawJson = gDoc.RootElement.GetProperty("candidates")[0].GetProperty("content").GetProperty("parts")[0].GetProperty("text").GetString() ?? "{}";
        rawJson = rawJson.Trim().Trim('`');
        if (rawJson.StartsWith("json", StringComparison.OrdinalIgnoreCase)) rawJson = rawJson[4..].Trim();

        var gSegments = new List<object>();
        var gChords = new List<object>();
        string gKey = "";
        int gBpm = 0;
        using (var parsed = JsonDocument.Parse(rawJson))
        {
            var pr = parsed.RootElement;
            if (pr.TryGetProperty("key", out var ke)) gKey = ke.GetString() ?? "";
            if (pr.TryGetProperty("bpm", out var be) && be.ValueKind == JsonValueKind.Number) gBpm = (int)Math.Round(be.GetDouble());
            if (pr.TryGetProperty("chords", out var chArr) && chArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var c in chArr.EnumerateArray())
                {
                    gChords.Add(new
                    {
                        chord = c.TryGetProperty("chord", out var cs) ? cs.GetString() : "",
                        start = c.TryGetProperty("start", out var st) ? st.GetDouble() : 0.0,
                        end = c.TryGetProperty("end", out var en) ? en.GetDouble() : 0.0,
                    });
                }
            }
            if (pr.TryGetProperty("segments", out var segArr) && segArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var s in segArr.EnumerateArray())
                {
                    gSegments.Add(new
                    {
                        text = s.TryGetProperty("text", out var st) ? st.GetString() : "",
                        chordPro = s.TryGetProperty("chordPro", out var cp) ? cp.GetString() : "",
                        start = s.TryGetProperty("start", out var ss) ? ss.GetDouble() : 0.0,
                        end = s.TryGetProperty("end", out var se) ? se.GetDouble() : 0.0,
                    });
                }
            }
        }

        return Results.Ok(new
        {
            configured = true,
            provider = $"Google {usedModel} (Gratis)",
            text = "",
            language = lang ?? "auto",
            key = gKey,
            bpm = gBpm,
            chords = gChords,
            words = Array.Empty<object>(),
            segments = gSegments,
        });
    }

    // Option 2: Groq Whisper or OpenAI Whisper
    var useGroq = !string.IsNullOrWhiteSpace(groqKey);
    var apiKey = useGroq ? groqKey : openaiKey;
    var endpoint = useGroq
        ? "https://api.groq.com/openai/v1/audio/transcriptions"
        : "https://api.openai.com/v1/audio/transcriptions";
    var model = useGroq ? "whisper-large-v3-turbo" : "whisper-1";

    using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(120) };
    using var mp = new MultipartFormDataContent();
    await using var stream = file.OpenReadStream();
    using var fileContent = new StreamContent(stream);
    fileContent.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(file.ContentType ?? "audio/mpeg");
    mp.Add(fileContent, "file", string.IsNullOrWhiteSpace(file.FileName) ? "audio.mp3" : file.FileName);
    mp.Add(new StringContent(model), "model");
    mp.Add(new StringContent("verbose_json"), "response_format");
    mp.Add(new StringContent("word"), "timestamp_granularities[]");
    mp.Add(new StringContent("segment"), "timestamp_granularities[]");
    if (!string.IsNullOrWhiteSpace(lang) && lang != "auto")
        mp.Add(new StringContent(lang), "language");

    using var req = new HttpRequestMessage(HttpMethod.Post, endpoint) { Content = mp };
    req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", apiKey);

    using var res = await http.SendAsync(req);
    var body = await res.Content.ReadAsStringAsync();
    if (!res.IsSuccessStatusCode)
        return Results.Json(new { configured = true, error = $"Error del servicio Whisper ({(int)res.StatusCode}): {body}" }, statusCode: 502);

    using var doc = JsonDocument.Parse(body);
    var root = doc.RootElement;
    var words = new List<object>();
    if (root.TryGetProperty("words", out var wArr) && wArr.ValueKind == JsonValueKind.Array)
    {
        foreach (var w in wArr.EnumerateArray())
        {
            words.Add(new
            {
                word = w.TryGetProperty("word", out var wt) ? wt.GetString() : "",
                start = w.TryGetProperty("start", out var ws) ? ws.GetDouble() : 0.0,
                end = w.TryGetProperty("end", out var we) ? we.GetDouble() : 0.0,
            });
        }
    }
    var segments = new List<object>();
    if (root.TryGetProperty("segments", out var sArr) && sArr.ValueKind == JsonValueKind.Array)
    {
        foreach (var s in sArr.EnumerateArray())
        {
            segments.Add(new
            {
                text = s.TryGetProperty("text", out var st) ? st.GetString() : "",
                start = s.TryGetProperty("start", out var ss) ? ss.GetDouble() : 0.0,
                end = s.TryGetProperty("end", out var se) ? se.GetDouble() : 0.0,
            });
        }
    }

    return Results.Ok(new
    {
        configured = true,
        provider = useGroq ? "Groq Whisper (Gratis)" : "OpenAI Whisper",
        text = root.TryGetProperty("text", out var txt) ? txt.GetString() : "",
        language = root.TryGetProperty("language", out var lg) ? lg.GetString() : "",
        words,
        segments,
    });
});

app.Run();

public sealed record CheckoutRequest(string? Email, string? Plan = "annual");
public sealed record ActivateRequest(string LicenseKey, string MachineId, string? MachineName);
public sealed record ValidateRequest(string? LicenseKey, string? MachineId);
public sealed record DeactivateRequest(string LicenseKey, string MachineId);
public sealed record AdminGenerateRequest(string? Email, string? Plan, int MaxDevices = 2);
