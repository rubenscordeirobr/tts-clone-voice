using VoiceCloneBenchmark.Models;

namespace VoiceCloneBenchmark.Abstractions;

/// <summary>
/// Payload de áudio devolvido pela implementação concreta do provedor.
/// </summary>
/// <param name="Bytes">Conteúdo binário do áudio já decodificado (base64 resolvido, PCM encapsulado em WAV, etc.).</param>
/// <param name="Format">Extensão do arquivo, incluindo o ponto (ex.: ".mp3").</param>
public readonly record struct ProviderAudio(byte[] Bytes, string Format)
{
    public static ProviderAudio Wav(byte[] bytes) => new(bytes, AudioFormats.Wav);

    public static ProviderAudio Mp3(byte[] bytes) => new(bytes, AudioFormats.Mp3);
}
