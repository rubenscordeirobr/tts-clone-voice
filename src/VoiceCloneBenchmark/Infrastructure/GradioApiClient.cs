using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace VoiceCloneBenchmark.Infrastructure;

/// <summary>
/// Cliente mínimo para a API HTTP exposta por apps Gradio 4/5 — o formato em que as demos
/// oficiais de F5-TTS e OpenVoice são publicadas em Docker.
///
/// Fluxo completo:
///   1. <c>POST {prefix}/upload</c>            → sobe o WAV de referência, devolve o caminho no servidor.
///   2. <c>POST {prefix}/call/{fn}</c>         → enfileira a chamada, devolve um <c>event_id</c>.
///   3. <c>GET  {prefix}/call/{fn}/{eventId}</c> → SSE; o evento <c>complete</c> traz o resultado.
///   4. <c>GET  {prefix}/file={path}</c>       → baixa o áudio gerado.
/// </summary>
public sealed class GradioApiClient(HttpClient httpClient, string apiPrefix = "/gradio_api")
{
    private readonly string _prefix = "/" + apiPrefix.Trim('/');

    /// <summary>Envia um arquivo e devolve o caminho temporário atribuído pelo servidor Gradio.</summary>
    public async Task<string> UploadFileAsync(
        ReadOnlyMemory<byte> content,
        string fileName,
        string contentType,
        CancellationToken cancellationToken)
    {
        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(content.ToArray());
        file.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        form.Add(file, "files", fileName);

        using var response = await httpClient.PostAsync($"{_prefix}/upload", form, cancellationToken).ConfigureAwait(false);
        using var json = await response.ReadJsonAsync("Gradio", "Upload do áudio de referência", cancellationToken).ConfigureAwait(false);

        // A resposta é um array de caminhos: ["/tmp/gradio/<hash>/reference.wav"]
        if (json.RootElement.ValueKind != JsonValueKind.Array || json.RootElement.GetArrayLength() == 0)
            throw new ProviderException($"Upload Gradio devolveu um payload inesperado: {HttpExtensions.Truncate(json.RootElement.GetRawText(), 300)}");

        return json.RootElement[0].GetString()
               ?? throw new ProviderException("Upload Gradio devolveu um caminho nulo.");
    }

    /// <summary>Monta o descritor de arquivo que o Gradio espera em componentes Audio/File.</summary>
    public static JsonObject FileReference(string serverPath) => new()
    {
        ["path"] = serverPath,
        ["meta"] = new JsonObject { ["_type"] = "gradio.FileData" }
    };

    /// <summary>
    /// Invoca a função e aguarda a conclusão. <paramref name="data"/> deve seguir
    /// exatamente a ordem dos <c>inputs</c> declarados no <c>Interface</c>/<c>Blocks</c> —
    /// consulte <c>/?view=api</c> na demo para confirmar a assinatura.
    /// </summary>
    public async Task<JsonElement> CallAsync(
        string functionName,
        JsonArray data,
        CancellationToken cancellationToken)
    {
        var payload = new JsonObject { ["data"] = data };

        using var request = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json");
        using var queued = await httpClient.PostAsync($"{_prefix}/call/{functionName}", request, cancellationToken).ConfigureAwait(false);
        using var queuedJson = await queued.ReadJsonAsync("Gradio", $"Chamada de '{functionName}'", cancellationToken).ConfigureAwait(false);

        var eventId = queuedJson.RootElement.FindStringProperty("event_id", "eventId", "hash")
                      ?? throw new ProviderException($"Gradio não retornou 'event_id' para '{functionName}'.");

        return await ReadResultAsync(functionName, eventId, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Consome o stream SSE até o evento <c>complete</c> (ou <c>error</c>).</summary>
    private async Task<JsonElement> ReadResultAsync(string functionName, string eventId, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{_prefix}/call/{functionName}/{eventId}");
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));

        using var response = await httpClient
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);

        await response.EnsureSuccessAsync("Gradio", $"Leitura do resultado de '{functionName}'", cancellationToken).ConfigureAwait(false);

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var reader = new StreamReader(stream, Encoding.UTF8);

        string? currentEvent = null;

        while (!cancellationToken.IsCancellationRequested)
        {
            var line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
            if (line is null)
                break;

            if (line.StartsWith("event:", StringComparison.Ordinal))
            {
                currentEvent = line[6..].Trim();
                continue;
            }

            if (!line.StartsWith("data:", StringComparison.Ordinal))
                continue;

            var data = line[5..].Trim();
            if (data.Length == 0)
                continue;

            switch (currentEvent)
            {
                case "complete":
                    // O documento precisa sobreviver ao dispose: clonamos o elemento.
                    using (var document = JsonDocument.Parse(data))
                        return document.RootElement.Clone();

                case "error":
                    throw new ProviderException(
                        $"Gradio reportou erro em '{functionName}': {HttpExtensions.Truncate(data, 400)}");
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        throw new ProviderException($"O stream SSE de '{functionName}' terminou sem o evento 'complete'.");
    }

    /// <summary>
    /// Localiza a primeira referência de arquivo no resultado (procura por <c>url</c> ou <c>path</c>,
    /// em qualquer nível) e baixa o conteúdo.
    /// </summary>
    public async Task<byte[]> DownloadResultFileAsync(JsonElement result, CancellationToken cancellationToken)
    {
        var reference = FindFileReference(result)
                        ?? throw new ProviderException(
                            $"Nenhum arquivo encontrado no resultado do Gradio: {HttpExtensions.Truncate(result.GetRawText(), 300)}");

        var requestUri = reference.StartsWith("http", StringComparison.OrdinalIgnoreCase)
            ? reference
            : $"{_prefix}/file={reference.TrimStart('/')}";

        using var response = await httpClient.GetAsync(requestUri, cancellationToken).ConfigureAwait(false);
        await response.EnsureSuccessAsync("Gradio", "Download do áudio gerado", cancellationToken).ConfigureAwait(false);

        return await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Varredura recursiva por "url" (preferencial) ou "path" dentro do resultado.</summary>
    private static string? FindFileReference(JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                if (element.TryGetProperty("url", out var url) && url.ValueKind == JsonValueKind.String)
                    return url.GetString();

                if (element.TryGetProperty("path", out var path) && path.ValueKind == JsonValueKind.String)
                    return path.GetString();

                foreach (var property in element.EnumerateObject())
                {
                    var nested = FindFileReference(property.Value);
                    if (nested is not null)
                        return nested;
                }

                return null;

            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                {
                    var nested = FindFileReference(item);
                    if (nested is not null)
                        return nested;
                }

                return null;

            case JsonValueKind.String:
                var value = element.GetString();
                return value is not null && LooksLikeAudioPath(value) ? value : null;

            default:
                return null;
        }
    }

    private static bool LooksLikeAudioPath(string value)
        => value.EndsWith(".wav", StringComparison.OrdinalIgnoreCase)
           || value.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase)
           || value.EndsWith(".flac", StringComparison.OrdinalIgnoreCase)
           || value.EndsWith(".ogg", StringComparison.OrdinalIgnoreCase);
}
