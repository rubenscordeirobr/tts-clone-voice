using VoiceCloneBenchmark.Models;

namespace VoiceCloneBenchmark.Benchmarking;

/// <summary>Fase reportada ao dashboard enquanto o benchmark roda.</summary>
public enum BenchmarkPhase
{
    /// <summary>O provedor foi descartado antes de rodar (desabilitado ou sem credencial).</summary>
    Skipped,

    /// <summary>Aquecimento em andamento (resultado descartado).</summary>
    WarmingUp,

    /// <summary>Requisição disparada.</summary>
    Running,

    /// <summary>Uma execução terminou (com sucesso ou falha).</summary>
    Completed
}

/// <summary>Evento de progresso emitido pelo <see cref="BenchmarkRunner"/>.</summary>
/// <param name="ProviderName">Chave do provedor.</param>
/// <param name="DisplayName">Nome amigável.</param>
/// <param name="Kind">Self-hosted ou cloud.</param>
/// <param name="Phase">Fase atual.</param>
/// <param name="RunNumber">Repetição corrente (1-based).</param>
/// <param name="TotalRuns">Total de repetições configuradas.</param>
/// <param name="Result">Resultado, presente nas fases <see cref="BenchmarkPhase.Completed"/> e <see cref="BenchmarkPhase.Skipped"/>.</param>
public readonly record struct BenchmarkProgress(
    string ProviderName,
    string DisplayName,
    ProviderKind Kind,
    BenchmarkPhase Phase,
    int RunNumber,
    int TotalRuns,
    VoiceCloneResult? Result);
