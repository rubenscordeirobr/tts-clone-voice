namespace VoiceCloneBenchmark.Models;

/// <summary>Raiz do <c>summary_report.json</c>.</summary>
public sealed class BenchmarkReport
{
    public required string BenchmarkId { get; init; }
    public required DateTimeOffset StartedAtUtc { get; init; }
    public required DateTimeOffset FinishedAtUtc { get; init; }

    /// <summary>Duração total da rodada (equivale à latência do provedor mais lento, pois tudo roda em paralelo).</summary>
    public required long TotalElapsedMilliseconds { get; init; }

    public required BenchmarkEnvironmentInfo Environment { get; init; }
    public required BenchmarkInputInfo Input { get; init; }
    public required BenchmarkSettingsInfo Settings { get; init; }
    public required BenchmarkTotals Totals { get; init; }

    /// <summary>Estatísticas por provedor (min/avg/mediana/p95/max quando <c>RunsPerProvider &gt; 1</c>).</summary>
    public required IReadOnlyList<ProviderAggregate> Aggregates { get; init; }

    /// <summary>Todos os resultados individuais, na ordem de conclusão.</summary>
    public required IReadOnlyList<VoiceCloneResult> Results { get; init; }
}

public sealed class BenchmarkEnvironmentInfo
{
    public required string MachineName { get; init; }
    public required string OperatingSystem { get; init; }
    public required string RuntimeVersion { get; init; }
    public required string ProcessArchitecture { get; init; }
    public required int ProcessorCount { get; init; }
}

public sealed class BenchmarkInputInfo
{
    public required string ReferenceAudioPath { get; init; }
    public required long ReferenceAudioSizeBytes { get; init; }
    public double? ReferenceDurationSeconds { get; init; }
    public required string ReferenceAudioFormat { get; init; }
    public string? ReferenceTranscript { get; init; }
    public required string PromptTextPath { get; init; }
    public required int TextCharacterCount { get; init; }
    public required int TextWordCount { get; init; }
    public required string Text { get; init; }
}

public sealed class BenchmarkSettingsInfo
{
    public required int RunsPerProvider { get; init; }
    public required int MaxDegreeOfParallelism { get; init; }
    public required bool WarmupEnabled { get; init; }
    public required string Language { get; init; }
    public required IReadOnlyList<string> ExecutedProviders { get; init; }
    public required IReadOnlyList<string> SkippedProviders { get; init; }
}

public sealed class BenchmarkTotals
{
    public required int ProvidersRegistered { get; init; }
    public required int ProvidersExecuted { get; init; }
    public required int ProvidersSkipped { get; init; }
    public required int RunsTotal { get; init; }
    public required int RunsSucceeded { get; init; }
    public required int RunsFailed { get; init; }
    public required double SuccessRate { get; init; }
    public string? FastestProvider { get; init; }
    public long? FastestMilliseconds { get; init; }
    public string? SlowestProvider { get; init; }
    public long? SlowestMilliseconds { get; init; }
}
