using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using VoiceCloneBenchmark.Abstractions;

namespace VoiceCloneBenchmark.Infrastructure;

/// <summary>
/// Helpers de HTTP compartilhados pelos provedores: leitura de áudio com validação,
/// extração de mensagem de erro legível e montagem de multipart.
/// </summary>
public static class HttpExtensions
{
    private const int MaxErrorBodyChars = 2000;

    /// <summary>
    /// Garante 2xx; caso contrário lê o corpo (texto) e lança <see cref="ProviderException"/>
    /// com a mensagem de erro do provedor já extraída do JSON quando possível.
    /// </summary>
    public static async Task EnsureSuccessAsync(
        this HttpResponseMessage response,
        string providerName,
        string operation,
        CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode)
            return;

        var body = await SafeReadStringAsync(response, cancellationToken).ConfigureAwait(false);
        var detail = ExtractErrorMessage(body);

        var message = $"{operation} falhou: HTTP {(int)response.StatusCode} {response.ReasonPhrase}"
                      + (string.IsNullOrWhiteSpace(detail) ? string.Empty : $" — {detail}");

        throw new ProviderException(message, response.StatusCode, body);
    }

    /// <summary>
    /// Lê a resposta como áudio, validando que o servidor não devolveu JSON/HTML de erro
    /// com status 200 (comportamento comum de wrappers Gradio e FastAPI mal configurados).
    /// </summary>
    public static async Task<ProviderAudio> ReadAudioAsync(
        this HttpResponseMessage response,
        string providerName,
        string operation,
        string fallbackFormat,
        CancellationToken cancellationToken)
    {
        await response.EnsureSuccessAsync(providerName, operation, cancellationToken).ConfigureAwait(false);

        var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);

        if (bytes.Length == 0)
            throw new ProviderException($"{operation} retornou HTTP 200 com corpo vazio.", response.StatusCode);

        var contentType = response.Content.Headers.ContentType?.MediaType;

        // Status 200 + content-type textual = erro disfarçado.
        if (contentType is not null && IsTextual(contentType))
        {
            var text = Encoding.UTF8.GetString(bytes, 0, Math.Min(bytes.Length, MaxErrorBodyChars));
            throw new ProviderException(
                $"{operation} retornou '{contentType}' em vez de áudio — {ExtractErrorMessage(text) ?? Truncate(text, 300)}",
                response.StatusCode,
                text);
        }

        // Magic bytes vencem o Content-Type declarado: alguns servidores mentem.
        var detected = AudioInspector.DetectFormat(bytes);
        var format = detected
                     ?? Models.AudioFormats.FromContentType(contentType, fallbackFormat);

        if (detected is null && bytes.Length < 512 && LooksLikeText(bytes))
        {
            var text = Encoding.UTF8.GetString(bytes);
            throw new ProviderException(
                $"{operation} retornou uma carga muito pequena e não binária: {Truncate(text, 300)}",
                response.StatusCode,
                text);
        }

        return new ProviderAudio(bytes, format);
    }

    /// <summary>Lê e desserializa a resposta JSON, com erro descritivo em caso de payload inesperado.</summary>
    public static async Task<JsonDocument> ReadJsonAsync(
        this HttpResponseMessage response,
        string providerName,
        string operation,
        CancellationToken cancellationToken)
    {
        await response.EnsureSuccessAsync(providerName, operation, cancellationToken).ConfigureAwait(false);

        var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

        if (string.IsNullOrWhiteSpace(body))
            throw new ProviderException($"{operation} retornou corpo vazio (esperava JSON).", response.StatusCode);

        try
        {
            return JsonDocument.Parse(body);
        }
        catch (JsonException ex)
        {
            throw new ProviderException(
                $"{operation} retornou um JSON inválido: {Truncate(body, 300)}",
                response.StatusCode, body, ex);
        }
    }

    /// <summary>Cria o <c>StringContent</c> JSON com UTF-8 e o media type correto.</summary>
    public static StringContent JsonBody<T>(T payload, JsonSerializerOptions? options = null)
        => new(JsonSerializer.Serialize(payload, options ?? JsonDefaults.Request), Encoding.UTF8, "application/json");

    /// <summary>Anexa o áudio de referência ao multipart com nome de campo, filename e content-type corretos.</summary>
    public static void AddReferenceAudio(this MultipartFormDataContent form, CloneRequestContext context, string fieldName)
    {
        var audio = new ByteArrayContent(context.ReferenceBytes.ToArray());
        audio.Headers.ContentType = new MediaTypeHeaderValue(context.ReferenceContentType);
        form.Add(audio, fieldName, context.ReferenceFileName);
    }

    /// <summary>Adiciona um campo de texto ao multipart apenas quando o valor não é nulo/vazio.</summary>
    public static void AddTextField(this MultipartFormDataContent form, string name, string? value)
    {
        if (value is null)
            return;

        // Sem aspas no nome e com charset explícito: alguns servidores Python (Starlette/FastAPI)
        // interpretam mal campos sem Content-Type quando o texto tem acentuação.
        var content = new StringContent(value, Encoding.UTF8);
        content.Headers.ContentType = new MediaTypeHeaderValue("text/plain") { CharSet = "utf-8" };
        form.Add(content, name);
    }

    /// <summary>Mescla os pares de <c>Providers:X:Extra</c> como campos adicionais do formulário.</summary>
    public static void AddExtraFields(this MultipartFormDataContent form, IReadOnlyDictionary<string, string> extra)
    {
        foreach (var (key, value) in extra)
            form.AddTextField(key, value);
    }

    /// <summary>Tenta achar uma propriedade string em um JSON, testando vários nomes possíveis.</summary>
    public static string? FindStringProperty(this JsonElement element, params string[] candidateNames)
    {
        foreach (var name in candidateNames)
        {
            if (element.ValueKind == JsonValueKind.Object &&
                element.TryGetProperty(name, out var value))
            {
                switch (value.ValueKind)
                {
                    case JsonValueKind.String:
                        return value.GetString();
                    case JsonValueKind.Number:
                        return value.GetRawText();
                }
            }
        }

        return null;
    }

    private static bool IsTextual(string mediaType)
        => mediaType.StartsWith("text/", StringComparison.OrdinalIgnoreCase)
           || mediaType.Equals("application/json", StringComparison.OrdinalIgnoreCase)
           || mediaType.Equals("application/problem+json", StringComparison.OrdinalIgnoreCase)
           || mediaType.Equals("application/xml", StringComparison.OrdinalIgnoreCase);

    private static bool LooksLikeText(ReadOnlySpan<byte> bytes)
    {
        foreach (var b in bytes)
        {
            if (b == 0 || (b < 0x09 && b != 0x0A && b != 0x0D))
                return false;
        }

        return true;
    }

    private static async Task<string> SafeReadStringAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            return Truncate(body, MaxErrorBodyChars);
        }
        catch (Exception ex)
        {
            return $"(falha ao ler o corpo da resposta: {ex.Message})";
        }
    }

    /// <summary>
    /// Extrai a mensagem humana de um corpo de erro, cobrindo os formatos mais comuns:
    /// <c>{"detail": …}</c> (FastAPI), <c>{"error": {"message": …}}</c> (OpenAI-like),
    /// <c>{"message": …}</c>, <c>{"error_message": …}</c>.
    /// </summary>
    public static string? ExtractErrorMessage(string? body)
    {
        if (string.IsNullOrWhiteSpace(body))
            return null;

        var trimmed = body.TrimStart();
        if (!trimmed.StartsWith('{') && !trimmed.StartsWith('['))
            return Truncate(StripHtml(body), 300);

        try
        {
            using var document = JsonDocument.Parse(trimmed);
            var root = document.RootElement;

            if (root.ValueKind == JsonValueKind.Object)
            {
                foreach (var key in new[] { "detail", "message", "error_message", "msg", "reason" })
                {
                    if (!root.TryGetProperty(key, out var node))
                        continue;

                    if (node.ValueKind == JsonValueKind.String)
                        return Truncate(node.GetString(), 400);

                    return Truncate(node.GetRawText(), 400);
                }

                if (root.TryGetProperty("error", out var error))
                {
                    if (error.ValueKind == JsonValueKind.String)
                        return Truncate(error.GetString(), 400);

                    var nested = error.FindStringProperty("message", "detail", "status", "code");
                    if (nested is not null)
                        return Truncate(nested, 400);
                }
            }

            return Truncate(trimmed, 400);
        }
        catch (JsonException)
        {
            return Truncate(body, 300);
        }
    }

    private static string StripHtml(string value)
    {
        if (!value.Contains('<'))
            return value.Trim();

        var builder = new StringBuilder(value.Length);
        var insideTag = false;

        foreach (var c in value)
        {
            switch (c)
            {
                case '<': insideTag = true; break;
                case '>': insideTag = false; builder.Append(' '); break;
                default:
                    if (!insideTag) builder.Append(c);
                    break;
            }
        }

        return string.Join(' ', builder.ToString().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    public static string Truncate(string? value, int maxLength)
    {
        if (string.IsNullOrEmpty(value))
            return string.Empty;

        value = value.Trim();
        return value.Length <= maxLength ? value : value[..maxLength] + "…";
    }
}

/// <summary>Opções compartilhadas de serialização.</summary>
public static class JsonDefaults
{
    /// <summary>Para corpos de requisição: sem indentação, ignora nulos.</summary>
    public static readonly JsonSerializerOptions Request = new()
    {
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = false
    };

    /// <summary>Para o <c>summary_report.json</c>: indentado, camelCase, acentos preservados.</summary>
    public static readonly JsonSerializerOptions Report = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };
}
