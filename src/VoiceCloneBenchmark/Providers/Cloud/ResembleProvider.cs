using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using VoiceCloneBenchmark.Abstractions;
using VoiceCloneBenchmark.Configuration;
using VoiceCloneBenchmark.Configuration.Providers;
using VoiceCloneBenchmark.Infrastructure;
using VoiceCloneBenchmark.Models;

namespace VoiceCloneBenchmark.Providers.Cloud;

/// <summary>
/// Resemble AI.
///
/// ⚠ DIFERENÇA ARQUITETURAL IMPORTANTE
/// Ao contrário de ElevenLabs/Cartesia/Play.ht, a Resemble NÃO expõe um endpoint que
/// aceite o WAV no corpo e devolva o áudio clonado na mesma chamada. O modelo dela é:
///   • a voz é um RECURSO PERSISTENTE, criada a partir de um dataset;
///   • o "Rapid Voice Clone" cria essa voz de forma ASSÍNCRONA a partir de uma URL PÚBLICA
///     (dataset_url) — ou seja, exige hospedar a amostra em algum lugar acessível;
///   • a síntese é feita depois, referenciando voice_uuid + project_uuid.
///
/// PREPARAÇÃO NO PAINEL (uma única vez, ~2 minutos):
///   1. https://app.resemble.ai → Projects → crie um projeto → copie o Project UUID.
///   2. Voices → Create Voice → Rapid Clone → suba o seu reference.wav → copie o Voice UUID.
///   3. Settings → API → copie o token.
///   4. Preencha ProjectUuid, VoiceUuid e ApiKey no appsettings.Local.json.
///
/// MODOS DE SÍNTESE:
///   • Stream (padrão, SÍNCRONO — é o comparável no benchmark)
///       POST https://f.cluster.resemble.ai/stream
///       { voice_uuid, project_uuid, data, sample_rate, precision }
///       → devolve WAV direto no corpo. Header: Authorization: Bearer &lt;token&gt;.
///
///   • Clip (ASSÍNCRONO — inclui o tempo de fila do serviço)
///       POST /api/v2/projects/{project_uuid}/clips
///       { title, body: "&lt;speak&gt;…&lt;/speak&gt;", voice_uuid, is_public:false, is_archived:false }
///       → depois faz polling em GET …/clips/{uuid} até audio_src ficar disponível,
///         e por fim baixa o arquivo. A latência medida inclui o polling.
///
/// RAPID VOICE CLONE (opcional, EnableRapidVoiceClone = true):
///   POST /api/v2/voices  { name, dataset_url, callback_uri }
///   Exige DatasetUrl apontando para o WAV em uma URL pública (S3, Blob, ngrok…).
///   Como a criação é assíncrona e pode levar minutos, ela NÃO é recomendada dentro
///   do benchmark — deixe false e use um VoiceUuid pronto.
/// </summary>
public sealed class ResembleProvider(
    IHttpClientFactory httpClientFactory,
    IOptionsMonitor<ResembleOptions> options,
    IOptions<BenchmarkOptions> benchmarkOptions,
    ILogger<ResembleProvider> logger)
    : VoiceCloneProviderBase<ResembleOptions>(httpClientFactory, options, benchmarkOptions, logger)
{
    public const string Key = "Resemble";

    /// <summary>Nome do segundo HttpClient nomeado (host de streaming).</summary>
    public const string StreamClientKey = "Resemble.Stream";

    public override string ProviderName => Key;

    public override ProviderKind Kind => ProviderKind.Cloud;

    protected override string DefaultAudioFormat => AudioFormats.Wav;

    protected override ProviderReadiness ValidateSpecificConfiguration()
    {
        var opt = Options;

        var hasVoice = ProviderOptions.IsMeaningful(opt.VoiceUuid);
        var canClone = opt.EnableRapidVoiceClone && ProviderOptions.IsMeaningful(opt.DatasetUrl);

        if (!hasVoice && !canClone)
            return ProviderReadiness.NotReady(
                "Configure Providers:Resemble:VoiceUuid (crie a voz no painel — Rapid Clone) " +
                "ou habilite EnableRapidVoiceClone com uma DatasetUrl pública.");

        if (!ProviderOptions.IsMeaningful(opt.ProjectUuid))
            return ProviderReadiness.NotReady(
                "Providers:Resemble:ProjectUuid não configurado — a Resemble sintetiza sempre dentro de um projeto.");

        return ProviderReadiness.Ready;
    }

    protected override async Task<ProviderAudio> ExecuteAsync(CloneRequestContext context, CancellationToken cancellationToken)
    {
        var opt = Options;
        var apiClient = CreateClient();                  // https://app.resemble.ai
        var streamClient = CreateClient(StreamClientKey); // https://f.cluster.resemble.ai

        var voiceUuid = opt.VoiceUuid;

        if (!ProviderOptions.IsMeaningful(voiceUuid))
            voiceUuid = await CreateRapidVoiceCloneAsync(apiClient, opt, context, cancellationToken).ConfigureAwait(false);

        context.MarkPreparationComplete();
        context.SetMetadata("voiceUuid", voiceUuid!);
        context.SetMetadata("projectUuid", opt.ProjectUuid!);
        context.SetMetadata("synthesisMode", opt.SynthesisMode.ToString());

        return opt.SynthesisMode == ResembleSynthesisMode.Clip
            ? await SynthesizeViaClipAsync(apiClient, opt, context, voiceUuid!, cancellationToken).ConfigureAwait(false)
            : await SynthesizeViaStreamAsync(streamClient, opt, context, voiceUuid!, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Caminho síncrono — o único realmente comparável com os demais provedores.</summary>
    private async Task<ProviderAudio> SynthesizeViaStreamAsync(
        HttpClient client, ResembleOptions opt, CloneRequestContext context, string voiceUuid, CancellationToken cancellationToken)
    {
        var payload = new Dictionary<string, object?>
        {
            ["voice_uuid"] = voiceUuid,
            ["project_uuid"] = opt.ProjectUuid,
            ["data"] = context.Text,
            ["sample_rate"] = opt.SampleRate,
            ["precision"] = opt.Precision
        };

        payload.MergeExtra(opt.Extra);

        var url = opt.StreamBaseUrl.TrimEnd('/') + "/" + opt.StreamPath.TrimStart('/');

        using var body = HttpExtensions.JsonBody(payload);
        using var response = await client.PostAsync(url, body, cancellationToken).ConfigureAwait(false);
        context.LastHttpStatusCode = (int)response.StatusCode;

        await response.EnsureSuccessAsync(ProviderName, "Síntese Resemble (/stream)", cancellationToken).ConfigureAwait(false);

        var raw = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);

        if (raw.Length == 0)
            throw new ProviderException("O endpoint /stream retornou corpo vazio.");

        // O cluster pode devolver PCM cru dependendo de `precision`; EnsureWav normaliza.
        var bits = opt.Precision.Contains("32", StringComparison.OrdinalIgnoreCase) ? 32 : 16;
        return ProviderAudio.Wav(WavWriter.EnsureWav(raw, opt.SampleRate, channels: 1, bitsPerSample: bits));
    }

    /// <summary>Caminho assíncrono: cria o clipe e faz polling até o áudio ficar pronto.</summary>
    private async Task<ProviderAudio> SynthesizeViaClipAsync(
        HttpClient client, ResembleOptions opt, CloneRequestContext context, string voiceUuid, CancellationToken cancellationToken)
    {
        var clipsUrl = $"{opt.ApiBaseUrl.TrimEnd('/')}{opt.ProjectsPath}/{opt.ProjectUuid}/clips";

        var payload = new Dictionary<string, object?>
        {
            ["title"] = $"vcbench-{DateTime.UtcNow:yyyyMMddHHmmss}",
            // O corpo aceita SSML; envolvemos em <speak> porque é o formato esperado pela v2.
            ["body"] = $"<speak>{System.Security.SecurityElement.Escape(context.Text)}</speak>",
            ["voice_uuid"] = voiceUuid,
            ["is_public"] = false,
            ["is_archived"] = false,
            ["sample_rate"] = opt.SampleRate,
            ["output_format"] = AudioFormats.Normalize(opt.OutputFormat, AudioFormats.Wav).TrimStart('.'),
            ["precision"] = opt.Precision,
            ["include_timestamps"] = false
        };

        payload.MergeExtra(opt.Extra);

        string clipUuid;
        string? audioSource;

        using (var body = HttpExtensions.JsonBody(payload))
        using (var response = await client.PostAsync(clipsUrl, body, cancellationToken).ConfigureAwait(false))
        {
            context.LastHttpStatusCode = (int)response.StatusCode;

            using var json = await response
                .ReadJsonAsync(ProviderName, "Criação do clipe Resemble", cancellationToken)
                .ConfigureAwait(false);

            var item = GetItem(json.RootElement);
            clipUuid = item.FindStringProperty("uuid", "id")
                       ?? throw new ProviderException(
                           $"A criação do clipe não devolveu 'uuid': {HttpExtensions.Truncate(json.RootElement.GetRawText(), 300)}");

            audioSource = item.FindStringProperty("audio_src", "audio_url", "src");
        }

        context.SetMetadata("clipUuid", clipUuid);

        // Polling até o áudio ficar disponível.
        for (var attempt = 0; attempt < opt.ClipPollMaxAttempts && string.IsNullOrWhiteSpace(audioSource); attempt++)
        {
            await Task.Delay(opt.ClipPollIntervalMilliseconds, cancellationToken).ConfigureAwait(false);

            using var pollResponse = await client
                .GetAsync($"{clipsUrl}/{clipUuid}", cancellationToken)
                .ConfigureAwait(false);

            context.LastHttpStatusCode = (int)pollResponse.StatusCode;

            using var pollJson = await pollResponse
                .ReadJsonAsync(ProviderName, "Consulta do clipe Resemble", cancellationToken)
                .ConfigureAwait(false);

            var item = GetItem(pollJson.RootElement);
            audioSource = item.FindStringProperty("audio_src", "audio_url", "src");

            var status = item.FindStringProperty("status", "state");
            if (string.Equals(status, "failed", StringComparison.OrdinalIgnoreCase))
                throw new ProviderException($"A Resemble reportou falha na geração do clipe {clipUuid}.");
        }

        if (string.IsNullOrWhiteSpace(audioSource))
            throw new ProviderException(
                $"O clipe {clipUuid} não ficou pronto após " +
                $"{opt.ClipPollMaxAttempts * opt.ClipPollIntervalMilliseconds / 1000.0:0.#}s de polling.");

        // Download do arquivo final (CDN — não leva os headers de autenticação).
        using var download = await client.GetAsync(audioSource, cancellationToken).ConfigureAwait(false);

        return await download
            .ReadAudioAsync(ProviderName, "Download do clipe Resemble", DefaultAudioFormat, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Rapid Voice Clone. A API v2 espera uma URL PÚBLICA da amostra — não há upload direto.
    /// A criação é assíncrona: o retorno traz a voz em status "processing"/"pending".
    /// </summary>
    private async Task<string> CreateRapidVoiceCloneAsync(
        HttpClient client, ResembleOptions opt, CloneRequestContext context, CancellationToken cancellationToken)
    {
        if (!ProviderOptions.IsMeaningful(opt.DatasetUrl))
            throw new ProviderException(
                "Rapid Voice Clone habilitado mas Providers:Resemble:DatasetUrl está vazio. " +
                "A Resemble não aceita upload direto: publique o reference.wav em uma URL acessível.");

        var payload = new Dictionary<string, object?>
        {
            ["name"] = BuildTemporaryVoiceName(),
            ["dataset_url"] = opt.DatasetUrl,
            ["consent"] = true
        };

        var url = $"{opt.ApiBaseUrl.TrimEnd('/')}{opt.VoicesPath}";

        using var body = HttpExtensions.JsonBody(payload);
        using var response = await client.PostAsync(url, body, cancellationToken).ConfigureAwait(false);
        context.LastHttpStatusCode = (int)response.StatusCode;

        using var json = await response
            .ReadJsonAsync(ProviderName, "Rapid Voice Clone (Resemble /v2/voices)", cancellationToken)
            .ConfigureAwait(false);

        var item = GetItem(json.RootElement);

        var uuid = item.FindStringProperty("uuid", "id")
                   ?? throw new ProviderException(
                       $"Rapid Voice Clone não devolveu 'uuid': {HttpExtensions.Truncate(json.RootElement.GetRawText(), 300)}");

        Logger.LogInformation(
            "{Provider}: voz {Uuid} criada por Rapid Clone. O treinamento é assíncrono — " +
            "a primeira síntese pode falhar até o status virar 'ready'.", ProviderName, uuid);

        return uuid;
    }

    /// <summary>A v2 encapsula o recurso em <c>{"success":true,"item":{…}}</c>; toleramos ambos os formatos.</summary>
    private static JsonElement GetItem(JsonElement root)
        => root.ValueKind == JsonValueKind.Object && root.TryGetProperty("item", out var item) ? item : root;
}
