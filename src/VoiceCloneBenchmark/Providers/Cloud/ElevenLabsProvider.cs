using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using VoiceCloneBenchmark.Abstractions;
using VoiceCloneBenchmark.Configuration;
using VoiceCloneBenchmark.Configuration.Providers;
using VoiceCloneBenchmark.Infrastructure;
using VoiceCloneBenchmark.Models;

namespace VoiceCloneBenchmark.Providers.Cloud;

/// <summary>
/// ElevenLabs — Instant Voice Cloning (IVC).
///
/// FLUXO COMPLETO (modo InstantVoiceClone, padrão):
///   1. POST /v1/voices/add            multipart: name + files[] (a amostra) + remove_background_noise
///      → { "voice_id": "..." }        ← esta é a etapa de "clonagem" (PreparationMs)
///   2. POST /v1/text-to-speech/{voice_id}?output_format=mp3_44100_128
///      JSON: { text, model_id, voice_settings }
///      → bytes de áudio               ← esta é a etapa de síntese (SynthesisMs)
///   3. DELETE /v1/voices/{voice_id}   ← limpeza, fora do cronômetro
///
/// AUTENTICAÇÃO: header `xi-api-key` (NÃO é Bearer).
///
/// MODO ExistingVoice: crie a voz uma vez no painel (VoiceLab → Add Voice → Instant),
/// copie o Voice ID e coloque em Providers:ElevenLabs:VoiceId. O provedor pula a etapa 1
/// e mede apenas a latência pura de TTS — é o número comparável com Cartesia/PlayHT
/// quando eles também usam voz pré-existente.
///
/// MODO SpeechToSpeech: POST /v1/speech-to-speech/{voice_id} envia um ÁUDIO DE ORIGEM
/// (multipart, campo `audio`) e devolve a mesma fala no timbre alvo. Nesse modo o TEXTO
/// É IGNORADO — exige um VoiceId já existente como destino.
///
/// Modelos: eleven_multilingual_v2 (qualidade), eleven_turbo_v2_5, eleven_flash_v2_5 (~75 ms),
///          eleven_v3 (mais expressivo). Endpoint alternativo mais novo para clonagem: /v1/voices/ivc/create.
/// </summary>
public sealed class ElevenLabsProvider(
    IHttpClientFactory httpClientFactory,
    IOptionsMonitor<ElevenLabsOptions> options,
    IOptions<BenchmarkOptions> benchmarkOptions,
    ILogger<ElevenLabsProvider> logger)
    : VoiceCloneProviderBase<ElevenLabsOptions>(httpClientFactory, options, benchmarkOptions, logger)
{
    public const string Key = "ElevenLabs";

    public override string ProviderName => Key;

    public override ProviderKind Kind => ProviderKind.Cloud;

    protected override string DefaultAudioFormat => AudioFormats.Normalize(Options.OutputFormatQuery, AudioFormats.Mp3);

    protected override ProviderReadiness ValidateSpecificConfiguration()
    {
        var opt = Options;

        if (opt.Mode is CloudCloneMode.ExistingVoice or CloudCloneMode.SpeechToSpeech && !ProviderOptions.IsMeaningful(opt.VoiceId))
            return ProviderReadiness.NotReady(
                $"Mode = {opt.Mode} exige Providers:ElevenLabs:VoiceId (copie do painel em VoiceLab).");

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
            voiceId = await CreateInstantVoiceAsync(client, opt, context, cancellationToken).ConfigureAwait(false);
            isTemporaryVoice = true;
        }
        else
        {
            voiceId = opt.VoiceId!;
        }

        context.MarkPreparationComplete();
        context.SetMetadata("voiceId", voiceId);
        context.SetMetadata("modelId", opt.ModelId);
        context.SetMetadata("mode", opt.Mode.ToString());

        try
        {
            return opt.Mode == CloudCloneMode.SpeechToSpeech
                ? await SpeechToSpeechAsync(client, opt, context, voiceId, cancellationToken).ConfigureAwait(false)
                : await TextToSpeechAsync(client, opt, context, voiceId, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            // A remoção acontece fora do caminho crítico e nunca invalida um resultado bem-sucedido.
            if (isTemporaryVoice && opt.DeleteVoiceAfterRun)
                await TryDeleteAsync(client, BuildUrl($"/v1/voices/{voiceId}"), null, CancellationToken.None).ConfigureAwait(false);
        }
    }

    /// <summary>Etapa 1 — cria a voz temporária a partir da amostra.</summary>
    private async Task<string> CreateInstantVoiceAsync(
        HttpClient client, ElevenLabsOptions opt, CloneRequestContext context, CancellationToken cancellationToken)
    {
        using var form = new MultipartFormDataContent();
        form.AddTextField("name", BuildTemporaryVoiceName());
        form.AddTextField("description", "Voz temporária criada pelo VoiceCloneBenchmark.");
        form.AddTextField("remove_background_noise", opt.RemoveBackgroundNoise ? "true" : "false");

        // O campo é "files" (plural) — a API aceita várias amostras; enviamos uma.
        form.AddReferenceAudio(context, "files");
        form.AddExtraFields(opt.Extra);

        using var response = await client
            .PostAsync(BuildUrl(opt.AddVoicePath), form, cancellationToken)
            .ConfigureAwait(false);

        context.LastHttpStatusCode = (int)response.StatusCode;

        using var json = await response
            .ReadJsonAsync(ProviderName, "Criação da voz (ElevenLabs /v1/voices/add)", cancellationToken)
            .ConfigureAwait(false);

        return json.RootElement.FindStringProperty("voice_id", "voiceId")
               ?? throw new ProviderException(
                   $"A resposta de {opt.AddVoicePath} não contém 'voice_id': " +
                   HttpExtensions.Truncate(json.RootElement.GetRawText(), 300));
    }

    /// <summary>Etapa 2 — síntese.</summary>
    private async Task<ProviderAudio> TextToSpeechAsync(
        HttpClient client, ElevenLabsOptions opt, CloneRequestContext context, string voiceId, CancellationToken cancellationToken)
    {
        var url = UrlBuilder.WithQuery(
            BuildUrl($"{opt.TextToSpeechPath.TrimEnd('/')}/{voiceId}"),
            [new KeyValuePair<string, string?>("output_format", opt.OutputFormatQuery)]);

        var payload = new Dictionary<string, object?>
        {
            ["text"] = context.Text,
            ["model_id"] = opt.ModelId,
            ["voice_settings"] = new Dictionary<string, object?>
            {
                ["stability"] = opt.Stability,
                ["similarity_boost"] = opt.SimilarityBoost,
                ["style"] = opt.Style,
                ["use_speaker_boost"] = opt.UseSpeakerBoost
            }
        };

        // eleven_v3 e os modelos multilíngues aceitam language_code para forçar o idioma.
        if (!string.IsNullOrWhiteSpace(Language) && opt.ModelId.Contains("multilingual", StringComparison.OrdinalIgnoreCase))
            payload["language_code"] = Language;

        payload.MergeExtra(opt.Extra);

        using var body = HttpExtensions.JsonBody(payload);
        using var response = await client.PostAsync(url, body, cancellationToken).ConfigureAwait(false);
        context.LastHttpStatusCode = (int)response.StatusCode;

        return await response
            .ReadAudioAsync(ProviderName, "Síntese ElevenLabs (/v1/text-to-speech)", DefaultAudioFormat, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Speech-to-Speech: converte a fala do arquivo de referência para o timbre do VoiceId.
    /// O texto do benchmark não participa — o conteúdo falado vem do próprio áudio.
    /// </summary>
    private async Task<ProviderAudio> SpeechToSpeechAsync(
        HttpClient client, ElevenLabsOptions opt, CloneRequestContext context, string voiceId, CancellationToken cancellationToken)
    {
        var url = UrlBuilder.WithQuery(
            BuildUrl($"{opt.SpeechToSpeechPath.TrimEnd('/')}/{voiceId}"),
            [new KeyValuePair<string, string?>("output_format", opt.OutputFormatQuery)]);

        using var form = new MultipartFormDataContent();
        form.AddReferenceAudio(context, "audio");
        form.AddTextField("model_id", string.IsNullOrWhiteSpace(opt.Model) ? "eleven_multilingual_sts_v2" : opt.Model!);
        form.AddTextField("remove_background_noise", opt.RemoveBackgroundNoise ? "true" : "false");
        form.AddTextField("voice_settings", System.Text.Json.JsonSerializer.Serialize(new
        {
            stability = opt.Stability,
            similarity_boost = opt.SimilarityBoost,
            style = opt.Style,
            use_speaker_boost = opt.UseSpeakerBoost
        }, JsonDefaults.Request));

        context.SetMetadata("warning", "Modo SpeechToSpeech ignora o texto do benchmark — o conteúdo vem do áudio de referência.");

        using var response = await client.PostAsync(url, form, cancellationToken).ConfigureAwait(false);
        context.LastHttpStatusCode = (int)response.StatusCode;

        return await response
            .ReadAudioAsync(ProviderName, "Síntese ElevenLabs (/v1/speech-to-speech)", DefaultAudioFormat, cancellationToken)
            .ConfigureAwait(false);
    }
}
