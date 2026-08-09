using VoiceCloneBenchmark.Models;

namespace VoiceCloneBenchmark.Abstractions;

/// <summary>
/// Canal interno pelo qual o <c>BenchmarkRunner</c> injeta o estado da rodada nos provedores
/// sem poluir o contrato público <see cref="IVoiceCloneProvider"/> — que permanece exatamente
/// com a assinatura especificada.
/// </summary>
internal interface IBenchmarkContextAware
{
    /// <summary>Entrada compartilhada da rodada (áudio de referência já em memória).</summary>
    BenchmarkInput? Input { get; set; }

    /// <summary>Número da repetição corrente, propagado para o <c>VoiceCloneResult</c>.</summary>
    int CurrentRunNumber { get; set; }
}
