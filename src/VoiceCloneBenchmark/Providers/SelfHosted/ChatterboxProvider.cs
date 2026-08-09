using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using VoiceCloneBenchmark.Abstractions;
using VoiceCloneBenchmark.Configuration;
using VoiceCloneBenchmark.Configuration.Providers;
using VoiceCloneBenchmark.Infrastructure;
using VoiceCloneBenchmark.Models;

namespace VoiceCloneBenchmark.Providers.SelfHosted;

/// <summary>
/// Chatterbox TTS (Resemble AI, open-source) rodando em container.
///
/// Como subir (fork travisvn, o mais usado como API):
///   docker run -d --gpus all -p 4123:4123 \
///     -v ./voices:/app/voices ghcr.io/travisvn/chatterbox-tts-api:latest
///
/// Modos suportados:
///   • Multipart (padrão) — POST /v1/audio/speech/upload
///       campos: input, voice_file (o WAV de referência VAI NA REQUISIÇÃO), exaggeration,
///               cfg_weight, temperature, response_format.
///       É o modo ideal para benchmark zero-shot: nada precisa ser pré-carregado no servidor.
///
///   • OpenAiCompatible — POST /v1/audio/speech
///       JSON idêntico ao da OpenAI. O campo "voice" referencia um arquivo JÁ PRESENTE
///       na pasta de vozes montada no container (ex.: /app/voices/reference.wav → voice: "reference").
///
///   • CustomJson — POST /tts (fork devnen/Chatterbox-TTS-Server, porta 8004)
///       JSON com voice_mode="clone" + reference_audio_filename apontando para um arquivo
///       dentro de /app/reference_audio no container.
/// </summary>
public sealed class ChatterboxProvider(
    IHttpClientFactory httpClientFactory,
    IOptionsMonitor<ChatterboxOptions> options,
    IOptions<BenchmarkOptions> benchmarkOptions,
    ILogger<ChatterboxProvider> logger)
    : VoiceCloneProviderBase<ChatterboxOptions>(httpClientFactory, options, benchmarkOptions, logger)
{
    public const string Key = "Chatterbox";

    public override string ProviderName => Key;

    public override ProviderKind Kind => ProviderKind.SelfHosted;

    protected override async Task<ProviderAudio> ExecuteAsync(CloneRequestContext context, CancellationToken cancellationToken)
    {
        var opt = Options;
        var client = CreateClient();

        return opt.Mode switch
        {
            LocalApiMode.Multipart => await SynthesizeMultipartAsync(client, opt, context, cancellationToken).ConfigureAwait(false),
            LocalApiMode.OpenAiCompatible => await SynthesizeOpenAiAsync(client, opt, context, cancellationToken).ConfigureAwait(false),
            LocalApiMode.CustomJson => await SynthesizeCustomJsonAsync(client, opt, context, cancellationToken).ConfigureAwait(false),
            _ => throw new ProviderException($"Modo '{opt.Mode}' não é suportado pelo Chatterbox.")
        };
    }

    /// <summary>Envio do texto + WAV de referência em uma única requisição multipart.</summary>
    private async Task<ProviderAudio> SynthesizeMultipartAsync(
        HttpClient client, ChatterboxOptions opt, CloneRequestContext context, CancellationToken cancellationToken)
    {
        using var form = new MultipartFormDataContent();
        form.AddTextField(opt.TextFieldName, context.Text);
        form.AddReferenceAudio(context, opt.AudioFieldName);
        form.AddTextField("exaggeration", opt.Exaggeration.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture));
        form.AddTextField("cfg_weight", opt.CfgWeight.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture));
        form.AddTextField("temperature", opt.Temperature.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture));
        form.AddTextField("response_format", AudioFormats.Normalize(opt.OutputFormat).TrimStart('.'));
        form.AddExtraFields(opt.Extra);

        context.SetMetadata("mode", "multipart");
        context.SetMetadata("endpoint", opt.UploadPath);

        using var response = await client.PostAsync(BuildUrl(opt.UploadPath), form, cancellationToken).ConfigureAwait(false);
        context.LastHttpStatusCode = (int)response.StatusCode;

        return await response
            .ReadAudioAsync(ProviderName, "Síntese Chatterbox (multipart)", DefaultAudioFormat, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>Interface OpenAI: exige que a voz já exista na pasta montada no container.</summary>
    private async Task<ProviderAudio> SynthesizeOpenAiAsync(
        HttpClient client, ChatterboxOptions opt, CloneRequestContext context, CancellationToken cancellationToken)
    {
        // "voice" aceita o nome do arquivo (com ou sem extensão) dentro do volume de vozes.
        var voice = !string.IsNullOrWhiteSpace(opt.VoiceId)
            ? opt.VoiceId!
            : Path.GetFileNameWithoutExtension(opt.ReferenceAudioFilenameOnServer);

        var payload = new Dictionary<string, object?>
        {
            ["model"] = string.IsNullOrWhiteSpace(opt.Model) ? "tts-1" : opt.Model,
            ["input"] = context.Text,
            ["voice"] = voice,
            ["response_format"] = AudioFormats.Normalize(opt.OutputFormat).TrimStart('.'),
            ["exaggeration"] = opt.Exaggeration,
            ["cfg_weight"] = opt.CfgWeight,
            ["temperature"] = opt.Temperature
        };
        payload.MergeExtra(opt.Extra);

        context.SetMetadata("mode", "openai-compatible");
        context.SetMetadata("voice", voice);

        using var body = HttpExtensions.JsonBody(payload);
        using var response = await client.PostAsync(BuildUrl(opt.SpeechPath), body, cancellationToken).ConfigureAwait(false);
        context.LastHttpStatusCode = (int)response.StatusCode;

        return await response
            .ReadAudioAsync(ProviderName, "Síntese Chatterbox (/v1/audio/speech)", DefaultAudioFormat, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>Endpoint nativo do fork devnen — a referência precisa estar no volume do container.</summary>
    private async Task<ProviderAudio> SynthesizeCustomJsonAsync(
        HttpClient client, ChatterboxOptions opt, CloneRequestContext context, CancellationToken cancellationToken)
    {
        var payload = new Dictionary<string, object?>
        {
            ["text"] = context.Text,
            ["voice_mode"] = "clone",
            ["reference_audio_filename"] = opt.ReferenceAudioFilenameOnServer,
            ["output_format"] = AudioFormats.Normalize(opt.OutputFormat).TrimStart('.'),
            ["split_text"] = true,
            ["temperature"] = opt.Temperature,
            ["exaggeration"] = opt.Exaggeration,
            ["cfg_weight"] = opt.CfgWeight,
            ["language"] = Language
        };
        payload.MergeExtra(opt.Extra);

        context.SetMetadata("mode", "custom-json");
        context.SetMetadata("referenceOnServer", opt.ReferenceAudioFilenameOnServer);

        using var body = HttpExtensions.JsonBody(payload);
        using var response = await client.PostAsync(BuildUrl(opt.CustomPath), body, cancellationToken).ConfigureAwait(false);
        context.LastHttpStatusCode = (int)response.StatusCode;

        return await response
            .ReadAudioAsync(ProviderName, "Síntese Chatterbox (/tts)", DefaultAudioFormat, cancellationToken)
            .ConfigureAwait(false);
    }

}
