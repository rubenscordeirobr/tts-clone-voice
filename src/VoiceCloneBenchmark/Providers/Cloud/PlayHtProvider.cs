using System.Net.Http.Headers;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using VoiceCloneBenchmark.Abstractions;
using VoiceCloneBenchmark.Configuration;
using VoiceCloneBenchmark.Configuration.Providers;
using VoiceCloneBenchmark.Infrastructure;
using VoiceCloneBenchmark.Models;

namespace VoiceCloneBenchmark.Providers.Cloud;

/// <summary>
/// Play.ht — Instant Voice Cloning.
///
/// FLUXO (modo InstantVoiceClone, padrão):
///   1. POST /api/v2/cloned-voices/instant   multipart: sample_file + voice_name
///      → { "id": "s3://voice-cloning-zero-shot/<uuid>/<nome>/manifest.json", ... }
///        ATENÇÃO: o id é uma URI s3://, e é ela que vai no campo "voice" da síntese.
///   2. POST /api/v2/tts/stream              JSON: { text, voice, voice_engine, output_format, ... }
///      Header Accept: audio/mpeg → devolve o MP3 completo (stream fechado ao final).
///   3. DELETE /api/v2/cloned-voices         JSON no CORPO: { "voice_id": "s3://..." }
///      (é um DELETE com body — por isso usamos HttpRequestMessage manual)
///
/// AUTENTICAÇÃO: DUAS credenciais obrigatórias —
///   AUTHORIZATION: Bearer &lt;SECRET KEY&gt;
///   X-USER-ID: &lt;USER ID&gt;
/// Ambas ficam em https://play.ht/studio/api-access. Sem o UserId a API responde 403,
/// então o provedor é marcado como "pulado" se ele estiver vazio.
///
/// Engines: PlayDialog (conversacional), Play3.0-mini (multilíngue rápido),
///          PlayHT2.0-turbo, PlayHT2.0. Vozes clonadas exigem engine 2.0+ ou 3.0-mini.
/// </summary>
public sealed class PlayHtProvider(
    IHttpClientFactory httpClientFactory,
    IOptionsMonitor<PlayHtOptions> options,
    IOptions<BenchmarkOptions> benchmarkOptions,
    ILogger<PlayHtProvider> logger)
    : VoiceCloneProviderBase<PlayHtOptions>(httpClientFactory, options, benchmarkOptions, logger)
{
    public const string Key = "PlayHT";

    public override string ProviderName => Key;

    public override ProviderKind Kind => ProviderKind.Cloud;

    protected override string DefaultAudioFormat => AudioFormats.Normalize(Options.OutputFormat, AudioFormats.Mp3);

    protected override ProviderReadiness ValidateSpecificConfiguration()
    {
        var opt = Options;

        if (!ProviderOptions.IsMeaningful(opt.UserId))
            return ProviderReadiness.NotReady(
                "Providers:PlayHT:UserId não configurado — a API exige o header X-USER-ID além da chave secreta.");

        if (opt.Mode == CloudCloneMode.ExistingVoice && !ProviderOptions.IsMeaningful(opt.VoiceId))
            return ProviderReadiness.NotReady("Mode = ExistingVoice exige Providers:PlayHT:VoiceId.");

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
            voiceId = await CreateInstantCloneAsync(client, opt, context, cancellationToken).ConfigureAwait(false);
            isTemporaryVoice = true;
        }
        else
        {
            voiceId = opt.VoiceId!;
        }

        context.MarkPreparationComplete();
        context.SetMetadata("voiceId", voiceId);
        context.SetMetadata("voiceEngine", opt.VoiceEngine);

        try
        {
            return await SynthesizeAsync(client, opt, context, voiceId, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            if (isTemporaryVoice && opt.DeleteVoiceAfterRun)
                await DeleteClonedVoiceAsync(client, opt, voiceId).ConfigureAwait(false);
        }
    }

    private async Task<string> CreateInstantCloneAsync(
        HttpClient client, PlayHtOptions opt, CloneRequestContext context, CancellationToken cancellationToken)
    {
        using var form = new MultipartFormDataContent();
        form.AddTextField("voice_name", BuildTemporaryVoiceName());
        form.AddReferenceAudio(context, "sample_file");
        form.AddExtraFields(opt.Extra);

        using var response = await client
            .PostAsync(BuildUrl(opt.InstantClonePath), form, cancellationToken)
            .ConfigureAwait(false);

        context.LastHttpStatusCode = (int)response.StatusCode;

        using var json = await response
            .ReadJsonAsync(ProviderName, "Clonagem Play.ht (/cloned-voices/instant)", cancellationToken)
            .ConfigureAwait(false);

        return json.RootElement.FindStringProperty("id", "voice_id", "voiceId")
               ?? throw new ProviderException(
                   $"A resposta de {opt.InstantClonePath} não contém o id da voz: " +
                   HttpExtensions.Truncate(json.RootElement.GetRawText(), 300));
    }

    private async Task<ProviderAudio> SynthesizeAsync(
        HttpClient client, PlayHtOptions opt, CloneRequestContext context, string voiceId, CancellationToken cancellationToken)
    {
        var outputFormat = AudioFormats.Normalize(opt.OutputFormat, AudioFormats.Mp3).TrimStart('.');

        var payload = new Dictionary<string, object?>
        {
            ["text"] = context.Text,
            ["voice"] = voiceId,
            ["voice_engine"] = opt.VoiceEngine,
            ["output_format"] = outputFormat,
            ["quality"] = opt.Quality,
            ["speed"] = opt.Speed,
            ["sample_rate"] = opt.SampleRate,
            ["language"] = MapLanguage(Language)
        };

        payload.MergeExtra(opt.Extra);

        using var request = new HttpRequestMessage(HttpMethod.Post, BuildUrl(opt.StreamPath))
        {
            Content = HttpExtensions.JsonBody(payload)
        };

        // Sem este Accept a API pode devolver JSON com uma URL em vez do binário.
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(AudioFormats.ToContentType("." + outputFormat)));

        using var response = await client.SendAsync(request, cancellationToken).ConfigureAwait(false);
        context.LastHttpStatusCode = (int)response.StatusCode;

        return await response
            .ReadAudioAsync(ProviderName, "Síntese Play.ht (/tts/stream)", DefaultAudioFormat, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>DELETE com corpo JSON — formato exigido pela API do Play.ht.</summary>
    private async Task DeleteClonedVoiceAsync(HttpClient client, PlayHtOptions opt, string voiceId)
    {
        var body = new StringContent(
            System.Text.Json.JsonSerializer.Serialize(new { voice_id = voiceId }, JsonDefaults.Request),
            Encoding.UTF8,
            "application/json");

        await TryDeleteAsync(client, BuildUrl(opt.ClonedVoicesPath), body, CancellationToken.None).ConfigureAwait(false);
    }

    /// <summary>A API espera o nome do idioma por extenso em inglês, não o código ISO.</summary>
    private static string MapLanguage(string isoCode) => isoCode.ToLowerInvariant() switch
    {
        "pt" or "pt-br" or "pt-pt" => "portuguese",
        "en" or "en-us" or "en-gb" => "english",
        "es" => "spanish",
        "fr" => "french",
        "de" => "german",
        "it" => "italian",
        "nl" => "dutch",
        "pl" => "polish",
        "ru" => "russian",
        "tr" => "turkish",
        "ja" => "japanese",
        "ko" => "korean",
        "zh" or "zh-cn" => "mandarin",
        "ar" => "arabic",
        "hi" => "hindi",
        _ => "english"
    };
}
