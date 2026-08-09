using VoiceCloneBenchmark.Models;

namespace VoiceCloneBenchmark.Abstractions;

/// <summary>
/// Contrato único implementado por todo provedor de clonagem de voz zero-shot,
/// seja container Docker local ou API paga em nuvem.
/// Todas as implementações são registradas no DI como <c>IVoiceCloneProvider</c>
/// e resolvidas em bloco pelo <c>BenchmarkRunner</c>.
/// </summary>
public interface IVoiceCloneProvider
{
    /// <summary>
    /// Chave estável do provedor. É usada como: seção do appsettings.json,
    /// nome do <see cref="System.Net.Http.IHttpClientFactory"/> client e
    /// prefixo do arquivo de saída (<c>{ProviderName}_output.{ext}</c>).
    /// Não deve conter caracteres inválidos para nome de arquivo.
    /// </summary>
    string ProviderName { get; }

    /// <summary>Nome amigável para o dashboard (ex.: "ElevenLabs (Instant Voice Cloning)").</summary>
    string DisplayName { get; }

    /// <summary>Self-hosted (Docker) ou Cloud (API paga).</summary>
    ProviderKind Kind { get; }

    /// <summary>Reflete <c>"Enabled"</c> no appsettings.json.</summary>
    bool IsEnabled { get; }

    /// <summary>
    /// Valida a configuração antes de disparar a requisição.
    /// Provedores cloud sem API key e provedores locais sem BaseUrl retornam
    /// <see cref="ProviderReadiness.NotReady"/> e são pulados pelo runner.
    /// </summary>
    ProviderReadiness CheckReadiness();

    /// <summary>
    /// Executa a clonagem: envia o áudio de referência + o texto e devolve o áudio sintetizado.
    /// A implementação nunca deve lançar — toda exceção é convertida em
    /// <see cref="VoiceCloneResult"/> com <c>IsSuccess = false</c> pela classe base,
    /// garantindo que a falha de um provedor não derrube os demais no <c>Task.WhenAll</c>.
    /// </summary>
    Task<VoiceCloneResult> GenerateCloneAsync(string text, string referenceAudioPath, CancellationToken cancellationToken);
}
