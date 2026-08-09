using System.Text.Json.Serialization;

namespace VoiceCloneBenchmark.Models;

/// <summary>
/// Estatísticas consolidadas de um provedor. Com <c>RunsPerProvider = 1</c>
/// min/avg/median/p95/max colapsam para o mesmo valor.
/// </summary>
public sealed class ProviderAggregate
{
    public required string ProviderName { get; init; }
    public required string DisplayName { get; init; }

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public required ProviderKind Kind { get; init; }

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public required VoiceCloneStatus Status { get; init; }

    public required int Runs { get; init; }
    public required int SuccessCount { get; init; }
    public required int FailureCount { get; init; }

    /// <summary>0.0 a 1.0.</summary>
    public required double SuccessRate { get; init; }

    public long? MinMilliseconds { get; init; }
    public double? AverageMilliseconds { get; init; }
    public double? MedianMilliseconds { get; init; }
    public double? P95Milliseconds { get; init; }
    public long? MaxMilliseconds { get; init; }

    /// <summary>Desvio padrão amostral da latência — indicador de estabilidade do provedor.</summary>
    public double? StdDevMilliseconds { get; init; }

    public double? AveragePreparationMilliseconds { get; init; }
    public double? AverageSynthesisMilliseconds { get; init; }
    public double? AverageRealTimeFactor { get; init; }
    public double? AverageAudioDurationSeconds { get; init; }

    public string? AudioFormat { get; init; }
    public string? FirstOutputFilePath { get; init; }
    public string? LastErrorMessage { get; init; }

    /// <summary>Posição no ranking de latência média (1 = mais rápido). <c>null</c> quando não houve sucesso.</summary>
    public int? Rank { get; set; }

    /// <summary>Constrói o agregado a partir das execuções de um mesmo provedor.</summary>
    public static ProviderAggregate FromResults(IReadOnlyList<VoiceCloneResult> results)
    {
        ArgumentOutOfRangeException.ThrowIfZero(results.Count);

        var first = results[0];
        var successes = results.Where(r => r.IsSuccess).ToArray();
        var latencies = successes.Select(r => r.ElapsedMilliseconds).OrderBy(x => x).ToArray();

        // Status representativo: sucesso se ao menos uma execução funcionou;
        // caso contrário mantém o status da primeira execução (Skipped/Disabled/Timeout/Failed).
        var status = successes.Length > 0 ? VoiceCloneStatus.Success : first.Status;

        return new ProviderAggregate
        {
            ProviderName = first.ProviderName,
            DisplayName = string.IsNullOrWhiteSpace(first.DisplayName) ? first.ProviderName : first.DisplayName,
            Kind = first.Kind,
            Status = status,
            Runs = results.Count,
            SuccessCount = successes.Length,
            FailureCount = results.Count - successes.Length,
            SuccessRate = results.Count == 0 ? 0 : (double)successes.Length / results.Count,
            MinMilliseconds = latencies.Length > 0 ? latencies[0] : null,
            MaxMilliseconds = latencies.Length > 0 ? latencies[^1] : null,
            AverageMilliseconds = latencies.Length > 0 ? latencies.Average() : null,
            MedianMilliseconds = Percentile(latencies, 0.50),
            P95Milliseconds = Percentile(latencies, 0.95),
            StdDevMilliseconds = StdDev(latencies),
            AveragePreparationMilliseconds = successes.Length > 0 ? successes.Average(r => (double)r.PreparationMilliseconds) : null,
            AverageSynthesisMilliseconds = successes.Length > 0 ? successes.Average(r => (double)r.SynthesisMilliseconds) : null,
            AverageRealTimeFactor = successes.Where(r => r.RealTimeFactor is not null).Select(r => r.RealTimeFactor!.Value).DefaultIfEmpty().Average() is var rtf && rtf > 0 ? rtf : null,
            AverageAudioDurationSeconds = successes.Where(r => r.AudioDurationSeconds is not null).Select(r => r.AudioDurationSeconds!.Value).DefaultIfEmpty().Average() is var dur && dur > 0 ? dur : null,
            AudioFormat = successes.Length > 0 ? successes[0].AudioFormat : null,
            FirstOutputFilePath = successes.FirstOrDefault()?.OutputFilePath,
            LastErrorMessage = results.LastOrDefault(r => !string.IsNullOrWhiteSpace(r.ErrorMessage))?.ErrorMessage
        };
    }

    /// <summary>Percentil por interpolação linear sobre a amostra já ordenada.</summary>
    private static double? Percentile(long[] sorted, double percentile)
    {
        if (sorted.Length == 0) return null;
        if (sorted.Length == 1) return sorted[0];

        var position = (sorted.Length - 1) * percentile;
        var lower = (int)Math.Floor(position);
        var upper = (int)Math.Ceiling(position);

        return lower == upper
            ? sorted[lower]
            : sorted[lower] + (position - lower) * (sorted[upper] - sorted[lower]);
    }

    private static double? StdDev(long[] values)
    {
        if (values.Length < 2) return null;

        var mean = values.Average();
        var sumOfSquares = values.Sum(v => (v - mean) * (v - mean));
        return Math.Sqrt(sumOfSquares / (values.Length - 1));
    }
}
