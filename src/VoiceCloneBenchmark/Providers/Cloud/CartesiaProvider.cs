using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using VoiceCloneBenchmark.Abstractions;
using VoiceCloneBenchmark.Configuration;
using VoiceCloneBenchmark.Configuration.Providers;
using VoiceCloneBenchmark.Infrastructure;
using VoiceCloneBenchmark.Models;

namespace VoiceCloneBenchmark.Providers.Cloud;

/// <summary>
/// Cartesia Sonic — o provedor de menor latência do grupo (TTFB tipicamente &lt; 100 ms).
///
/// FLUXO (modo InstantVoiceClone, padrão):
///   1. POST /voices/clone   multipart: clip (o áudio), name, description, language,
///                                      mode (similarity|stability), enhance
///      → { "id": "...", "name": "...", ... }
///   2. POST /tts/bytes      JSON:
///      {
///        "model_id": "sonic-2",
///        "transcript": "...",
///        "voice": { "mode": "id", "id": "&lt;voice-id&gt;" },
///        "output_format": { "container": "wav", "encoding": "pcm_s16le", "sample_rate": 44100 },
///        "language": "pt"
///      }
///   3. DELETE /voices/{id}
///
/// AUTENTICAÇÃO: dois headers obrigatórios —
///   X-API-Key: &lt;sua chave&gt;
///   Cartesia-Version: 2024-11-13   (ajuste em Providers:Cartesia:ApiVersion conforme a doc vigente)
///
/// VARIANTE POR EMBEDDING (APIs mais antigas): /voices/clone/clip devolvia um vetor
/// `embedding`, usado como "voice": { "mode": "embedding", "embedding": [...] }.
/// Se a sua conta ainda estiver nessa versão, mude ClonePath e ajuste o payload —
/// o ponto de extensão está em BuildVoiceNode().
///
/// STREAMING: para medir time-to-first-byte real existe o WebSocket wss://api.cartesia.ai/tts/websocket.
/// Aqui usamos /tts/bytes porque o benchmark compara latência TOTAL até o áudio completo,
/// que é o único número comparável entre todos os 12 provedores.
/// </summary>
public sealed class CartesiaProvider(
    IHttpClientFactory httpClientFactory,
    IOptionsMonitor<CartesiaOptions> options,
    IOptions<BenchmarkOptions> benchmarkOptions,
    ILogger<CartesiaProvider> logger)
    : VoiceCloneProviderBase<CartesiaOptions>(httpClientFactory, options, benchmarkOptions, logger)
{
    public const string Key = "Cartesia";

    public override string ProviderName => Key;

    public override ProviderKind Kind => ProviderKind.Cloud;

    protected override ProviderReadiness ValidateSpecificConfiguration()
    {
        if (Options.Mode == CloudCloneMode.ExistingVoice && !ProviderOptions.IsMeaningful(Options.VoiceId))
            return ProviderReadiness.NotReady("Mode = ExistingVoice exige Providers:Cartesia:VoiceId.");

        return ProviderReadiness.Ready;
    }

    protected override async Task<ProviderAudio> ExecuteAsync(CloneRequestContext context, CancellationToken cancellationToken)
    {
        var opt = Options;
        var client = CreateClient();

        string voiceId;
        var isTemporaryVoice = false;

        if (opt.Mode == CloudCloneMode.InstantVoiceClone)
        {
            voiceId = await CloneVoiceAsync(client, opt, context, cancellationToken).ConfigureAwait(false);
            isTemporaryVoice = true;
        }
        else
        {
            voiceId = opt.VoiceId!;
        }

        context.MarkPreparationComplete();
        context.SetMetadata("voiceId", voiceId);
        context.SetMetadata("modelId", opt.ModelId);
        context.SetMetadata("cloneMode", opt.CloneMode);

        try
        {
            return await SynthesizeAsync(client, opt, context, voiceId, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            if (isTemporaryVoice && opt.DeleteVoiceAfterRun)
                await TryDeleteAsync(client, BuildUrl($"{opt.DeleteVoicePath.TrimEnd('/')}/{voiceId}"), null, CancellationToken.None)
                    .ConfigureAwait(false);
        }
    }

    private async Task<string> CloneVoiceAsync(
        HttpClient client, CartesiaOptions opt, CloneRequestContext context, CancellationToken cancellationToken)
    {
        using var form = new MultipartFormDataContent();
        form.AddReferenceAudio(context, "clip");
        form.AddTextField("name", BuildTemporaryVoiceName());
        form.AddTextField("description", "Voz temporária do VoiceCloneBenchmark.");
        form.AddTextField("language", Language);
        form.AddTextField("mode", opt.CloneMode);
        form.AddTextField("enhance", opt.Enhance ? "true" : "false");
        form.AddExtraFields(opt.Extra);

        using var response = await client
            .PostAsync(BuildUrl(opt.ClonePath), form, cancellationToken)
            .ConfigureAwait(false);

        context.LastHttpStatusCode = (int)response.StatusCode;

        using var json = await response
            .ReadJsonAsync(ProviderName, "Clonagem Cartesia (/voices/clone)", cancellationToken)
            .ConfigureAwait(false);

        return json.RootElement.FindStringProperty("id", "voice_id", "_id")
               ?? throw new ProviderException(
                   $"A resposta de {opt.ClonePath} não contém o id da voz: " +
                   HttpExtensions.Truncate(json.RootElement.GetRawText(), 300));
    }

    private async Task<ProviderAudio> SynthesizeAsync(
        HttpClient client, CartesiaOptions opt, CloneRequestContext context, string voiceId, CancellationToken cancellationToken)
    {
        var payload = new Dictionary<string, object?>
        {
            ["model_id"] = opt.ModelId,
            ["transcript"] = context.Text,
            ["voice"] = BuildVoiceNode(voiceId),
            ["output_format"] = BuildOutputFormat(opt),
            ["language"] = Language
        };

        payload.MergeExtra(opt.Extra);

        using var body = HttpExtensions.JsonBody(payload);
        using var response = await client.PostAsync(BuildUrl(opt.TtsBytesPath), body, cancellationToken).ConfigureAwait(false);
        context.LastHttpStatusCode = (int)response.StatusCode;

        return await response
            .ReadAudioAsync(ProviderName, "Síntese Cartesia (/tts/bytes)", DefaultAudioFormat, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Ponto de extensão para a variante por embedding:
    /// <c>{ "mode": "embedding", "embedding": [ ... ] }</c>.
    /// </summary>
    private static Dictionary<string, object?> BuildVoiceNode(string voiceId) => new()
    {
        ["mode"] = "id",
        ["id"] = voiceId
    };

    /// <summary>
    /// WAV e RAW usam <c>encoding</c> + <c>sample_rate</c>; MP3 usa <c>bit_rate</c> + <c>sample_rate</c>.
    /// Enviar a combinação errada resulta em HTTP 400.
    /// </summary>
    private static Dictionary<string, object?> BuildOutputFormat(CartesiaOptions opt)
    {
        var container = AudioFormats.Normalize(opt.OutputFormat).TrimStart('.');

        if (container.Equals("mp3", StringComparison.OrdinalIgnoreCase))
        {
            return new Dictionary<string, object?>
            {
                ["container"] = "mp3",
                ["sample_rate"] = opt.SampleRate,
                ["bit_rate"] = opt.Mp3BitRate
            };
        }

        return new Dictionary<string, object?>
        {
            ["container"] = container,           // "wav" ou "raw"
            ["encoding"] = opt.Encoding,         // pcm_s16le | pcm_f32le | pcm_mulaw | pcm_alaw
            ["sample_rate"] = opt.SampleRate
        };
    }
}
