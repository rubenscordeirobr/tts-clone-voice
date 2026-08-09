using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using VoiceCloneBenchmark.Abstractions;
using VoiceCloneBenchmark.Configuration;
using VoiceCloneBenchmark.Configuration.Providers;
using VoiceCloneBenchmark.Infrastructure;
using VoiceCloneBenchmark.Models;

namespace VoiceCloneBenchmark.Providers.SelfHosted;

/// <summary>
/// XTTS v2 (Coqui) — o clássico da clonagem zero-shot multilíngue local.
///
/// A. xtts-streaming-server (modo Multipart, padrão):
///      docker run -d --gpus all -p 8020:80 \
///        -e COQUI_TOS_AGREED=1 ghcr.io/coqui-ai/xtts-streaming-server:latest-cuda121
///
///    Fluxo de DUAS etapas — é por isso que este provedor tem PreparationMs relevante:
///      1. POST /clone_speaker  (multipart, campo wav_file)
///         → { "gpt_cond_latent": [[...]], "speaker_embedding": [...] }
///         Aqui acontece o "aprendizado" do timbre; é a parte cara.
///      2. POST /tts  (JSON com os latentes acima + text + language)
///         → string JSON contendo o WAV em base64.
///
///    Dica de benchmark: em produção os latentes são calculados uma vez e reaproveitados.
///    O relatório separa PreparationMs (etapa 1) de SynthesisMs (etapa 2) exatamente para
///    permitir comparar o cenário "clonagem a frio" com o cenário "voz já indexada".
///
/// B. Servidor clássico `tts-server` (modo CustomJson):
///      GET /api/tts?text=...&amp;speaker_wav=/caminho/no/container.wav&amp;language_id=pt
///    Requer o WAV montado como volume — configure SpeakerWavServerPath.
/// </summary>
public sealed class XttsProvider(
    IHttpClientFactory httpClientFactory,
    IOptionsMonitor<XttsOptions> options,
    IOptions<BenchmarkOptions> benchmarkOptions,
    ILogger<XttsProvider> logger)
    : VoiceCloneProviderBase<XttsOptions>(httpClientFactory, options, benchmarkOptions, logger)
{
    public const string Key = "XTTS";

    public override string ProviderName => Key;

    public override ProviderKind Kind => ProviderKind.SelfHosted;

    protected override string DefaultAudioFormat => AudioFormats.Wav; // XTTS sempre devolve WAV

    protected override async Task<ProviderAudio> ExecuteAsync(CloneRequestContext context, CancellationToken cancellationToken)
    {
        var opt = Options;
        var client = CreateClient();

        return opt.Mode == LocalApiMode.CustomJson
            ? await SynthesizeLegacyAsync(client, opt, context, cancellationToken).ConfigureAwait(false)
            : await SynthesizeStreamingServerAsync(client, opt, context, cancellationToken).ConfigureAwait(false);
    }

    private async Task<ProviderAudio> SynthesizeStreamingServerAsync(
        HttpClient client, XttsOptions opt, CloneRequestContext context, CancellationToken cancellationToken)
    {
        // ---------- Etapa 1: extrair os latentes do falante ----------
        JsonNode speakerLatents;

        using (var form = new MultipartFormDataContent())
        {
            form.AddReferenceAudio(context, opt.AudioFieldName);

            using var cloneResponse = await client
                .PostAsync(BuildUrl(opt.CloneSpeakerPath), form, cancellationToken)
                .ConfigureAwait(false);

            context.LastHttpStatusCode = (int)cloneResponse.StatusCode;

            using var cloneJson = await cloneResponse
                .ReadJsonAsync(ProviderName, "Clonagem XTTS (/clone_speaker)", cancellationToken)
                .ConfigureAwait(false);

            speakerLatents = JsonNode.Parse(cloneJson.RootElement.GetRawText())
                             ?? throw new ProviderException("/clone_speaker devolveu um JSON vazio.");
        }

        if (speakerLatents is not JsonObject latentsObject
            || !latentsObject.ContainsKey("speaker_embedding")
            || !latentsObject.ContainsKey("gpt_cond_latent"))
        {
            throw new ProviderException(
                "/clone_speaker não devolveu 'speaker_embedding' e 'gpt_cond_latent'. " +
                "Confirme que a imagem é a xtts-streaming-server e não o tts-server clássico " +
                "(neste caso use Providers:XTTS:Mode = \"CustomJson\").");
        }

        context.MarkPreparationComplete();
        context.SetMetadata("mode", "xtts-streaming-server");
        context.SetMetadata("cloneSpeakerMs", context.PreparationMilliseconds.ToString());

        // ---------- Etapa 2: sintetizar com os latentes ----------
        var payload = new JsonObject
        {
            ["text"] = context.Text,
            ["language"] = Language,
            ["speaker_embedding"] = latentsObject["speaker_embedding"]!.DeepClone(),
            ["gpt_cond_latent"] = latentsObject["gpt_cond_latent"]!.DeepClone()
        };

        foreach (var (key, value) in opt.Extra)
            payload[key] = value;

        using var body = new StringContent(payload.ToJsonString(), System.Text.Encoding.UTF8, "application/json");
        using var ttsResponse = await client.PostAsync(BuildUrl(opt.TtsPath), body, cancellationToken).ConfigureAwait(false);
        context.LastHttpStatusCode = (int)ttsResponse.StatusCode;

        await ttsResponse.EnsureSuccessAsync(ProviderName, "Síntese XTTS (/tts)", cancellationToken).ConfigureAwait(false);

        return await ReadXttsAudioAsync(ttsResponse, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// O /tts do xtts-streaming-server responde com uma STRING JSON contendo o WAV em base64
    /// (e não com bytes puros). Aceitamos os dois formatos para tolerar forks.
    /// </summary>
    private static async Task<ProviderAudio> ReadXttsAudioAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var contentType = response.Content.Headers.ContentType?.MediaType ?? string.Empty;

        if (contentType.StartsWith("audio/", StringComparison.OrdinalIgnoreCase))
        {
            var raw = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
            return new ProviderAudio(raw, AudioInspector.DetectFormat(raw) ?? AudioFormats.Wav);
        }

        var text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

        if (string.IsNullOrWhiteSpace(text))
            throw new ProviderException("/tts retornou corpo vazio.");

        var base64 = text.Trim();

        // Resposta possível: "…base64…"  |  {"audio": "…base64…"}
        if (base64.StartsWith('{'))
        {
            using var document = JsonDocument.Parse(base64);
            base64 = document.RootElement.FindStringProperty("audio", "data", "wav", "audio_base64")
                     ?? throw new ProviderException(
                         $"/tts devolveu um JSON sem campo de áudio: {HttpExtensions.Truncate(base64, 300)}");
        }
        else if (base64.StartsWith('"'))
        {
            base64 = JsonSerializer.Deserialize<string>(base64) ?? string.Empty;
        }

        // Alguns forks devolvem data URI.
        var commaIndex = base64.IndexOf(',');
        if (base64.StartsWith("data:", StringComparison.OrdinalIgnoreCase) && commaIndex > 0)
            base64 = base64[(commaIndex + 1)..];

        byte[] bytes;
        try
        {
            bytes = Convert.FromBase64String(base64);
        }
        catch (FormatException ex)
        {
            throw new ProviderException(
                $"/tts devolveu um payload que não é base64 válido: {HttpExtensions.Truncate(base64, 200)}", null, base64, ex);
        }

        return new ProviderAudio(bytes, AudioInspector.DetectFormat(bytes) ?? AudioFormats.Wav);
    }

    /// <summary>
    /// Servidor clássico da lib Coqui TTS. Não faz upload: o WAV precisa existir dentro
    /// do container (monte ./input como volume).
    /// </summary>
    private async Task<ProviderAudio> SynthesizeLegacyAsync(
        HttpClient client, XttsOptions opt, CloneRequestContext context, CancellationToken cancellationToken)
    {
        var query = new Dictionary<string, string?>
        {
            ["text"] = context.Text,
            ["speaker_wav"] = opt.SpeakerWavServerPath,
            ["language_id"] = Language,
            ["speaker_id"] = opt.VoiceId,
            ["style_wav"] = null
        };

        foreach (var (key, value) in opt.Extra)
            query[key] = value;

        var url = UrlBuilder.WithQuery(BuildUrl(opt.LegacyTtsPath), query);

        context.SetMetadata("mode", "coqui-tts-server");
        context.SetMetadata("speakerWavServerPath", opt.SpeakerWavServerPath);

        using var response = await client.GetAsync(url, cancellationToken).ConfigureAwait(false);
        context.LastHttpStatusCode = (int)response.StatusCode;

        return await response
            .ReadAudioAsync(ProviderName, "Síntese Coqui TTS (/api/tts)", AudioFormats.Wav, cancellationToken)
            .ConfigureAwait(false);
    }
}
