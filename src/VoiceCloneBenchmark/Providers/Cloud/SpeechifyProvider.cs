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
/// Speechify (Simba) — sugestão extra de API paga. Preço competitivo e clonagem instantânea
/// com uma amostra curta.
///
/// FLUXO:
///   1. POST /v1/voices          multipart: name + sample (arquivo) + consent (JSON como string)
///      O campo `consent` é OBRIGATÓRIO e deve ser a serialização de
///        { "fullName": "...", "email": "..." }
///      declarando que o titular da voz autorizou a clonagem. Preencha
///      ConsentFullName/ConsentEmail no appsettings com dados reais do titular.
///      → { "id": "...", ... }
///   2. POST /v1/audio/speech    JSON: { input, voice_id, audio_format, model }
///      → { "audio_data": "&lt;base64&gt;", "audio_format": "mp3", "speech_marks": {...} }
///        ⚠ Diferente dos outros: a resposta é JSON com o áudio em BASE64, não binário.
///   3. DELETE /v1/voices/{id}
///
/// AUTENTICAÇÃO: Authorization: Bearer &lt;api key&gt;
/// Modelos: simba-english, simba-multilingual, simba-turbo.
/// </summary>
public sealed class SpeechifyProvider(
    IHttpClientFactory httpClientFactory,
    IOptionsMonitor<SpeechifyOptions> options,
    IOptions<BenchmarkOptions> benchmarkOptions,
    ILogger<SpeechifyProvider> logger)
    : VoiceCloneProviderBase<SpeechifyOptions>(httpClientFactory, options, benchmarkOptions, logger)
{
    public const string Key = "Speechify";

    public override string ProviderName => Key;

    public override ProviderKind Kind => ProviderKind.Cloud;

    protected override string DefaultAudioFormat => AudioFormats.Normalize(Options.OutputFormat, AudioFormats.Mp3);

    protected override ProviderReadiness ValidateSpecificConfiguration()
    {
        if (Options.Mode == CloudCloneMode.ExistingVoice && !ProviderOptions.IsMeaningful(Options.VoiceId))
            return ProviderReadiness.NotReady("Mode = ExistingVoice exige Providers:Speechify:VoiceId.");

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
            voiceId = await CreateVoiceAsync(client, opt, context, cancellationToken).ConfigureAwait(false);
            isTemporaryVoice = true;
        }
        else
        {
            voiceId = opt.VoiceId!;
        }

        context.MarkPreparationComplete();
        context.SetMetadata("voiceId", voiceId);
        context.SetMetadata("modelId", opt.ModelId);

        try
        {
            return await SynthesizeAsync(client, opt, context, voiceId, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            if (isTemporaryVoice && opt.DeleteVoiceAfterRun)
                await TryDeleteAsync(client, BuildUrl($"{opt.VoicesPath.TrimEnd('/')}/{voiceId}"), null, CancellationToken.None)
                    .ConfigureAwait(false);
        }
    }

    private async Task<string> CreateVoiceAsync(
        HttpClient client, SpeechifyOptions opt, CloneRequestContext context, CancellationToken cancellationToken)
    {
        // O consentimento vai como STRING JSON dentro de um campo do multipart.
        var consent = JsonSerializer.Serialize(
            new { fullName = opt.ConsentFullName, email = opt.ConsentEmail },
            JsonDefaults.Request);

        using var form = new MultipartFormDataContent();
        form.AddTextField("name", BuildTemporaryVoiceName());
        form.AddTextField("consent", consent);
        form.AddReferenceAudio(context, "sample");
        form.AddExtraFields(opt.Extra);

        using var response = await client
            .PostAsync(BuildUrl(opt.VoicesPath), form, cancellationToken)
            .ConfigureAwait(false);

        context.LastHttpStatusCode = (int)response.StatusCode;

        using var json = await response
            .ReadJsonAsync(ProviderName, "Criação da voz (Speechify /v1/voices)", cancellationToken)
            .ConfigureAwait(false);

        return json.RootElement.FindStringProperty("id", "voice_id", "voiceId")
               ?? throw new ProviderException(
                   $"A resposta de {opt.VoicesPath} não contém o id da voz: " +
                   HttpExtensions.Truncate(json.RootElement.GetRawText(), 300));
    }

    private async Task<ProviderAudio> SynthesizeAsync(
        HttpClient client, SpeechifyOptions opt, CloneRequestContext context, string voiceId, CancellationToken cancellationToken)
    {
        var audioFormat = AudioFormats.Normalize(opt.OutputFormat, AudioFormats.Mp3).TrimStart('.');

        var payload = new Dictionary<string, object?>
        {
            ["input"] = context.Text,
            ["voice_id"] = voiceId,
            ["audio_format"] = audioFormat,
            ["model"] = opt.ModelId,
            ["language"] = Language
        };

        payload.MergeExtra(opt.Extra);

        using var body = HttpExtensions.JsonBody(payload);
        using var response = await client.PostAsync(BuildUrl(opt.SpeechPath), body, cancellationToken).ConfigureAwait(false);
        context.LastHttpStatusCode = (int)response.StatusCode;

        // Alguns planos devolvem o binário direto; tratamos os dois casos.
        var contentType = response.Content.Headers.ContentType?.MediaType ?? string.Empty;

        if (contentType.StartsWith("audio/", StringComparison.OrdinalIgnoreCase))
        {
            return await response
                .ReadAudioAsync(ProviderName, "Síntese Speechify", DefaultAudioFormat, cancellationToken)
                .ConfigureAwait(false);
        }

        using var json = await response
            .ReadJsonAsync(ProviderName, "Síntese Speechify (/v1/audio/speech)", cancellationToken)
            .ConfigureAwait(false);

        var base64 = json.RootElement.FindStringProperty("audio_data", "audioData", "audio")
                     ?? throw new ProviderException(
                         $"A resposta não contém 'audio_data': {HttpExtensions.Truncate(json.RootElement.GetRawText(), 300)}");

        var returnedFormat = json.RootElement.FindStringProperty("audio_format", "audioFormat") ?? audioFormat;

        byte[] bytes;
        try
        {
            bytes = Convert.FromBase64String(base64);
        }
        catch (FormatException ex)
        {
            throw new ProviderException("O campo 'audio_data' não é um base64 válido.", null, null, ex);
        }

        return new ProviderAudio(bytes, AudioInspector.DetectFormat(bytes) ?? AudioFormats.Normalize(returnedFormat, DefaultAudioFormat));
    }
}
