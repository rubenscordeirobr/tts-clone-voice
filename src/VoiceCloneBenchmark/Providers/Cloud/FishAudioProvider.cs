using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using VoiceCloneBenchmark.Abstractions;
using VoiceCloneBenchmark.Configuration;
using VoiceCloneBenchmark.Configuration.Providers;
using VoiceCloneBenchmark.Infrastructure;
using VoiceCloneBenchmark.Models;

namespace VoiceCloneBenchmark.Providers.Cloud;

/// <summary>
/// Fish Audio (OpenAudio S1) — sugestão extra. Excelente custo-benefício e o mesmo
/// modelo pode ser auto-hospedado (fish-speech), o que permite comparar
/// "mesmo modelo, nuvem × local" dentro deste benchmark.
///
/// FLUXO:
///   1. POST /model         multipart: title + type=tts + train_mode=fast + voices (arquivo)
///                          + texts (transcrição, opcional mas melhora o resultado)
///      → { "_id": "...", ... }   ← o id do modelo de voz criado
///   2. POST /v1/tts        JSON: { text, reference_id, format, mp3_bitrate, latency, normalize }
///      Header `model: s1` seleciona o motor (s1 | s1-mini | speech-1.6).
///      → bytes de áudio
///   3. DELETE /model/{id}
///
/// AUTENTICAÇÃO: Authorization: Bearer &lt;api key&gt;
///
/// OBSERVAÇÃO: a API oficial prefere msgpack para enviar áudio de referência INLINE
/// (sem criar modelo). Aqui usamos o caminho JSON + modelo persistente porque é
/// estável, documentado e dispensa uma dependência de serialização binária.
/// </summary>
public sealed class FishAudioProvider(
    IHttpClientFactory httpClientFactory,
    IOptionsMonitor<FishAudioOptions> options,
    IOptions<BenchmarkOptions> benchmarkOptions,
    ILogger<FishAudioProvider> logger)
    : VoiceCloneProviderBase<FishAudioOptions>(httpClientFactory, options, benchmarkOptions, logger)
{
    public const string Key = "FishAudio";

    public override string ProviderName => Key;

    public override ProviderKind Kind => ProviderKind.Cloud;

    protected override string DefaultAudioFormat => AudioFormats.Normalize(Options.OutputFormat, AudioFormats.Mp3);

    protected override ProviderReadiness ValidateSpecificConfiguration()
    {
        if (Options.Mode == CloudCloneMode.ExistingVoice && !ProviderOptions.IsMeaningful(Options.VoiceId))
            return ProviderReadiness.NotReady("Mode = ExistingVoice exige Providers:FishAudio:VoiceId (reference_id do modelo).");

        return ProviderReadiness.Ready;
    }

    protected override async Task<ProviderAudio> ExecuteAsync(CloneRequestContext context, CancellationToken cancellationToken)
    {
        var opt = Options;
        var client = CreateClient();

        string referenceId;
        var isTemporaryModel = false;

        if (opt.Mode == CloudCloneMode.InstantVoiceClone)
        {
            referenceId = await CreateVoiceModelAsync(client, opt, context, cancellationToken).ConfigureAwait(false);
            isTemporaryModel = true;
        }
        else
        {
            referenceId = opt.VoiceId!;
        }

        context.MarkPreparationComplete();
        context.SetMetadata("referenceId", referenceId);
        context.SetMetadata("engine", opt.ModelId);

        try
        {
            return await SynthesizeAsync(client, opt, context, referenceId, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            if (isTemporaryModel && opt.DeleteVoiceAfterRun)
                await TryDeleteAsync(client, BuildUrl($"{opt.ModelPath.TrimEnd('/')}/{referenceId}"), null, CancellationToken.None)
                    .ConfigureAwait(false);
        }
    }

    private async Task<string> CreateVoiceModelAsync(
        HttpClient client, FishAudioOptions opt, CloneRequestContext context, CancellationToken cancellationToken)
    {
        using var form = new MultipartFormDataContent();
        form.AddTextField("title", BuildTemporaryVoiceName());
        form.AddTextField("description", "Modelo temporário do VoiceCloneBenchmark.");
        form.AddTextField("type", "tts");
        form.AddTextField("train_mode", "fast");
        form.AddTextField("visibility", "private");
        form.AddReferenceAudio(context, "voices");

        // A transcrição da amostra é opcional, mas melhora sensivelmente a fidelidade.
        if (!string.IsNullOrWhiteSpace(context.ReferenceTranscript))
            form.AddTextField("texts", context.ReferenceTranscript);

        form.AddExtraFields(opt.Extra);

        using var response = await client
            .PostAsync(BuildUrl(opt.ModelPath), form, cancellationToken)
            .ConfigureAwait(false);

        context.LastHttpStatusCode = (int)response.StatusCode;

        using var json = await response
            .ReadJsonAsync(ProviderName, "Criação do modelo (Fish Audio /model)", cancellationToken)
            .ConfigureAwait(false);

        return json.RootElement.FindStringProperty("_id", "id", "model_id")
               ?? throw new ProviderException(
                   $"A resposta de {opt.ModelPath} não contém o id do modelo: " +
                   HttpExtensions.Truncate(json.RootElement.GetRawText(), 300));
    }

    private async Task<ProviderAudio> SynthesizeAsync(
        HttpClient client, FishAudioOptions opt, CloneRequestContext context, string referenceId, CancellationToken cancellationToken)
    {
        var format = AudioFormats.Normalize(opt.OutputFormat, AudioFormats.Mp3).TrimStart('.');

        var payload = new Dictionary<string, object?>
        {
            ["text"] = context.Text,
            ["reference_id"] = referenceId,
            ["format"] = format,
            ["mp3_bitrate"] = opt.Mp3BitRate,
            ["latency"] = opt.Latency,
            ["normalize"] = true,
            ["chunk_length"] = 200
        };

        payload.MergeExtra(opt.Extra);

        using var request = new HttpRequestMessage(HttpMethod.Post, BuildUrl(opt.TtsPath))
        {
            Content = HttpExtensions.JsonBody(payload)
        };

        // Header `model` seleciona o motor de síntese — não é um campo do corpo.
        request.Headers.TryAddWithoutValidation("model", opt.ModelId);

        using var response = await client.SendAsync(request, cancellationToken).ConfigureAwait(false);
        context.LastHttpStatusCode = (int)response.StatusCode;

        return await response
            .ReadAudioAsync(ProviderName, "Síntese Fish Audio (/v1/tts)", DefaultAudioFormat, cancellationToken)
            .ConfigureAwait(false);
    }
}
