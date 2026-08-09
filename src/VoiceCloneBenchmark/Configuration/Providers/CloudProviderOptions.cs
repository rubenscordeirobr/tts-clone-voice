namespace VoiceCloneBenchmark.Configuration.Providers;

// =====================================================================================
//  Opções dos provedores CLOUD (APIs pagas)
//  Regra global: sem ApiKey preenchida o provedor é PULADO (Status = Skipped),
//  nunca marcado como falha.
// =====================================================================================

/// <summary>Estratégia de clonagem das APIs pagas.</summary>
public enum CloudCloneMode
{
    /// <summary>Cria uma voz temporária a partir da referência, sintetiza e (opcionalmente) apaga a voz.</summary>
    InstantVoiceClone = 0,

    /// <summary>Usa um <c>VoiceId</c> já criado no painel — mede só a latência de síntese.</summary>
    ExistingVoice = 1,

    /// <summary>Speech-to-Speech: converte um áudio de origem para o timbre alvo (o texto é ignorado).</summary>
    SpeechToSpeech = 2
}

/// <summary>
/// ElevenLabs — Instant Voice Cloning.
/// Fluxo: <c>POST /v1/voices/add</c> (multipart) → <c>POST /v1/text-to-speech/{voice_id}</c> → <c>DELETE /v1/voices/{voice_id}</c>.
/// </summary>
public sealed class ElevenLabsOptions : ProviderOptions
{
    public CloudCloneMode Mode { get; set; } = CloudCloneMode.InstantVoiceClone;

    /// <summary>
    /// eleven_multilingual_v2 (qualidade), eleven_turbo_v2_5 (equilíbrio),
    /// eleven_flash_v2_5 (~75 ms, menor qualidade), eleven_v3 (mais expressivo).
    /// </summary>
    public string ModelId { get; set; } = "eleven_multilingual_v2";

    /// <summary>mp3_44100_128, mp3_44100_192 (Creator+), pcm_24000, ulaw_8000 …</summary>
    public string OutputFormatQuery { get; set; } = "mp3_44100_128";

    public string AddVoicePath { get; set; } = "/v1/voices/add";

    public string TextToSpeechPath { get; set; } = "/v1/text-to-speech";

    public string SpeechToSpeechPath { get; set; } = "/v1/speech-to-speech";

    public double Stability { get; set; } = 0.5;

    public double SimilarityBoost { get; set; } = 0.75;

    public double Style { get; set; } = 0.0;

    public bool UseSpeakerBoost { get; set; } = true;

    /// <summary>Remove ruído de fundo da amostra antes de clonar (custa alguns ms a mais).</summary>
    public bool RemoveBackgroundNoise { get; set; } = false;

    /// <summary>Apaga a voz temporária ao final. Desligue apenas para inspecionar no painel.</summary>
    public bool DeleteVoiceAfterRun { get; set; } = true;
}

/// <summary>
/// Cartesia Sonic — clonagem por clipe + TTS de baixa latência.
/// Fluxo: <c>POST /voices/clone</c> (multipart) → <c>POST /tts/bytes</c> → <c>DELETE /voices/{id}</c>.
/// </summary>
public sealed class CartesiaOptions : ProviderOptions
{
    public CloudCloneMode Mode { get; set; } = CloudCloneMode.InstantVoiceClone;

    /// <summary>Cabeçalho obrigatório <c>Cartesia-Version</c>. Atualize conforme a doc vigente.</summary>
    public string ApiVersion { get; set; } = "2024-11-13";

    /// <summary>sonic-2 / sonic-turbo / sonic (legado).</summary>
    public string ModelId { get; set; } = "sonic-2";

    public string ClonePath { get; set; } = "/voices/clone";

    public string TtsBytesPath { get; set; } = "/tts/bytes";

    public string DeleteVoicePath { get; set; } = "/voices";

    /// <summary>
    /// <c>similarity</c> = timbre mais fiel à amostra; <c>stability</c> = saída mais consistente.
    /// </summary>
    public string CloneMode { get; set; } = "similarity";

    /// <summary>Aplica realce/denoise no clipe antes de clonar.</summary>
    public bool Enhance { get; set; } = true;

    public int SampleRate { get; set; } = 44100;

    /// <summary>Encoding do container WAV: pcm_s16le, pcm_f32le, pcm_mulaw, pcm_alaw.</summary>
    public string Encoding { get; set; } = "pcm_s16le";

    /// <summary>Bitrate usado quando <c>OutputFormat = "mp3"</c>.</summary>
    public int Mp3BitRate { get; set; } = 128000;

    public bool DeleteVoiceAfterRun { get; set; } = true;
}

/// <summary>
/// Play.ht — Instant Voice Cloning.
/// Fluxo: <c>POST /api/v2/cloned-voices/instant</c> (multipart) → <c>POST /api/v2/tts/stream</c>
///        → <c>DELETE /api/v2/cloned-voices</c>.
/// Exige DOIS segredos: a secret key (Bearer) e o User ID (header <c>X-USER-ID</c>).
/// </summary>
public sealed class PlayHtOptions : ProviderOptions
{
    public CloudCloneMode Mode { get; set; } = CloudCloneMode.InstantVoiceClone;

    /// <summary>User ID da conta Play.ht — obrigatório junto da API key.</summary>
    public string? UserId { get; set; }

    /// <summary>PlayDialog / Play3.0-mini / PlayHT2.0 / PlayHT2.0-turbo.</summary>
    public string VoiceEngine { get; set; } = "Play3.0-mini";

    public string InstantClonePath { get; set; } = "/api/v2/cloned-voices/instant";

    public string StreamPath { get; set; } = "/api/v2/tts/stream";

    public string ClonedVoicesPath { get; set; } = "/api/v2/cloned-voices";

    /// <summary>draft, low, medium, high, premium.</summary>
    public string Quality { get; set; } = "medium";

    public double Speed { get; set; } = 1.0;

    public int SampleRate { get; set; } = 24000;

    public bool DeleteVoiceAfterRun { get; set; } = true;
}

/// <summary>
/// Resemble AI.
/// A API v2 é orientada a projetos: a clonagem "rapid" cria uma voz assíncrona a partir
/// de um dataset acessível publicamente. Para o benchmark, o caminho síncrono e realmente
/// comparável é usar um <c>VoiceUuid</c> já existente + o endpoint de streaming.
/// Veja os comentários em <c>ResembleProvider</c> para o passo a passo do painel.
/// </summary>
public sealed class ResembleOptions : ProviderOptions
{
    /// <summary><c>Stream</c> = síncrono (recomendado); <c>Clip</c> = assíncrono com polling.</summary>
    public ResembleSynthesisMode SynthesisMode { get; set; } = ResembleSynthesisMode.Stream;

    /// <summary>Host da API REST v2.</summary>
    public string ApiBaseUrl { get; set; } = "https://app.resemble.ai";

    /// <summary>Host do cluster de síntese síncrona (streaming).</summary>
    public string StreamBaseUrl { get; set; } = "https://f.cluster.resemble.ai";

    /// <summary>UUID do projeto criado no painel — obrigatório para gerar clipes.</summary>
    public string? ProjectUuid { get; set; }

    /// <summary>UUID da voz. Obrigatório no modo Stream/Clip.</summary>
    public string? VoiceUuid { get; set; }

    /// <summary>
    /// Tenta criar uma voz por Rapid Voice Clone antes de sintetizar.
    /// Requer que a amostra esteja acessível por URL pública (<see cref="DatasetUrl"/>).
    /// </summary>
    public bool EnableRapidVoiceClone { get; set; } = false;

    /// <summary>URL pública do WAV de referência, exigida pelo Rapid Voice Clone.</summary>
    public string? DatasetUrl { get; set; }

    public string StreamPath { get; set; } = "/stream";

    public string VoicesPath { get; set; } = "/api/v2/voices";

    public string ProjectsPath { get; set; } = "/api/v2/projects";

    public int SampleRate { get; set; } = 22050;

    /// <summary>PCM_16 / PCM_32 / MULAW.</summary>
    public string Precision { get; set; } = "PCM_16";

    /// <summary>Intervalo de polling no modo Clip.</summary>
    public int ClipPollIntervalMilliseconds { get; set; } = 500;

    public int ClipPollMaxAttempts { get; set; } = 120;
}

public enum ResembleSynthesisMode
{
    Stream = 0,
    Clip = 1
}

/// <summary>
/// Speechify — Voice Cloning API.
/// Fluxo: <c>POST /v1/voices</c> (multipart, exige objeto de consentimento) →
///        <c>POST /v1/audio/speech</c> (retorna base64) → <c>DELETE /v1/voices/{id}</c>.
/// </summary>
public sealed class SpeechifyOptions : ProviderOptions
{
    public CloudCloneMode Mode { get; set; } = CloudCloneMode.InstantVoiceClone;

    /// <summary>simba-english, simba-multilingual, simba-turbo.</summary>
    public string ModelId { get; set; } = "simba-multilingual";

    public string VoicesPath { get; set; } = "/v1/voices";

    public string SpeechPath { get; set; } = "/v1/audio/speech";

    /// <summary>Nome completo do titular da voz — parte do consentimento exigido pela API.</summary>
    public string ConsentFullName { get; set; } = "Voice Clone Benchmark";

    /// <summary>E-mail do titular da voz — parte do consentimento exigido pela API.</summary>
    public string ConsentEmail { get; set; } = "benchmark@example.com";

    public bool DeleteVoiceAfterRun { get; set; } = true;
}

/// <summary>
/// Fish Audio (OpenAudio S1).
/// Fluxo: <c>POST /model</c> (multipart, cria o modelo de voz) → <c>POST /v1/tts</c>
///        (JSON com <c>reference_id</c>) → <c>DELETE /model/{id}</c>.
/// </summary>
public sealed class FishAudioOptions : ProviderOptions
{
    public CloudCloneMode Mode { get; set; } = CloudCloneMode.InstantVoiceClone;

    /// <summary>Enviado no header <c>model</c>: s1, s1-mini, speech-1.6.</summary>
    public string ModelId { get; set; } = "s1";

    public string ModelPath { get; set; } = "/model";

    public string TtsPath { get; set; } = "/v1/tts";

    /// <summary>normal (melhor qualidade) ou balanced (~300 ms).</summary>
    public string Latency { get; set; } = "normal";

    public int Mp3BitRate { get; set; } = 128;

    public bool DeleteVoiceAfterRun { get; set; } = true;
}
