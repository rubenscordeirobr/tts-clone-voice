using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using VoiceCloneBenchmark.Configuration;
using VoiceCloneBenchmark.Infrastructure;
using VoiceCloneBenchmark.Models;

namespace VoiceCloneBenchmark.Benchmarking;

/// <summary>
/// Persiste o resultado da rodada: <c>summary_report.json</c> (machine-readable, ideal para
/// versionar e comparar rodadas) e <c>summary_report.md</c> (leitura humana / PR / wiki).
/// </summary>
public sealed class BenchmarkReportWriter(IOptions<BenchmarkOptions> options, ILogger<BenchmarkReportWriter> logger)
{
    private readonly BenchmarkOptions _options = options.Value;

    public async Task WriteAsync(BenchmarkReport report, string outputDirectory, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(outputDirectory);

        var jsonPath = Path.Combine(outputDirectory, "summary_report.json");
        var json = JsonSerializer.Serialize(report, JsonDefaults.Report);
        await File.WriteAllTextAsync(jsonPath, json, new UTF8Encoding(false), cancellationToken).ConfigureAwait(false);
        logger.LogInformation("Relatório JSON salvo em {Path}", jsonPath);

        if (_options.WriteMarkdownReport)
        {
            var markdownPath = Path.Combine(outputDirectory, "summary_report.md");
            await File.WriteAllTextAsync(markdownPath, BuildMarkdown(report), new UTF8Encoding(false), cancellationToken)
                .ConfigureAwait(false);
        }

        if (_options.WriteLatestPointer)
            await WriteLatestPointerAsync(outputDirectory, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Grava <c>output/latest.txt</c> apontando para a rodada mais recente.
    /// Usamos um arquivo de texto em vez de link simbólico porque criar symlink no Windows
    /// exige privilégio elevado ou Modo de Desenvolvedor.
    /// </summary>
    private async Task WriteLatestPointerAsync(string outputDirectory, CancellationToken cancellationToken)
    {
        try
        {
            var parent = Directory.GetParent(outputDirectory)?.FullName;
            if (parent is null)
                return;

            await File.WriteAllTextAsync(Path.Combine(parent, "latest.txt"), outputDirectory, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            logger.LogDebug("Não foi possível gravar o ponteiro 'latest.txt' — {Message}", ex.Message);
        }
    }

    private static string BuildMarkdown(BenchmarkReport report)
    {
        var ci = CultureInfo.InvariantCulture;
        var builder = new StringBuilder();

        builder.AppendLine("# Voice Clone Benchmark — Relatório");
        builder.AppendLine();
        builder.AppendLine($"- **ID:** `{report.BenchmarkId}`");
        builder.AppendLine($"- **Início (UTC):** {report.StartedAtUtc:yyyy-MM-dd HH:mm:ss}");
        builder.AppendLine($"- **Duração total da rodada:** {report.TotalElapsedMilliseconds.ToString("0", ci)} ms");
        builder.AppendLine($"- **Máquina:** {report.Environment.MachineName} — {report.Environment.OperatingSystem} ({report.Environment.ProcessorCount} vCPU)");
        builder.AppendLine($"- **Runtime:** {report.Environment.RuntimeVersion}");
        builder.AppendLine();

        builder.AppendLine("## Entrada");
        builder.AppendLine();
        builder.AppendLine($"- **Referência:** `{Path.GetFileName(report.Input.ReferenceAudioPath)}` " +
                           $"({report.Input.ReferenceAudioSizeBytes / 1024:N0} KB" +
                           (report.Input.ReferenceDurationSeconds is { } d ? $", {d.ToString("0.0", ci)}s" : string.Empty) + ")");
        builder.AppendLine($"- **Texto:** {report.Input.TextCharacterCount} caracteres / {report.Input.TextWordCount} palavras");
        builder.AppendLine($"- **Execuções por provedor:** {report.Settings.RunsPerProvider}");
        builder.AppendLine();
        builder.AppendLine("> " + report.Input.Text.ReplaceLineEndings(" "));
        builder.AppendLine();

        builder.AppendLine("## Resultados");
        builder.AppendLine();
        builder.AppendLine("| # | Provedor | Tipo | Status | Média (ms) | Min | Max | p95 | Prep | Síntese | RTF | Formato | Sucesso |");
        builder.AppendLine("|---|----------|------|--------|-----------:|----:|----:|----:|-----:|--------:|----:|---------|--------:|");

        foreach (var aggregate in report.Aggregates)
        {
            builder.Append(ci, $"| {(aggregate.Rank?.ToString(ci) ?? "–")} ");
            builder.Append(ci, $"| {aggregate.DisplayName} ");
            builder.Append(ci, $"| {(aggregate.Kind == ProviderKind.Cloud ? "Cloud" : "Docker")} ");
            builder.Append(ci, $"| {DescribeStatus(aggregate.Status)} ");
            builder.Append(ci, $"| {Format(aggregate.AverageMilliseconds)} ");
            builder.Append(ci, $"| {Format(aggregate.MinMilliseconds)} ");
            builder.Append(ci, $"| {Format(aggregate.MaxMilliseconds)} ");
            builder.Append(ci, $"| {Format(aggregate.P95Milliseconds)} ");
            builder.Append(ci, $"| {Format(aggregate.AveragePreparationMilliseconds)} ");
            builder.Append(ci, $"| {Format(aggregate.AverageSynthesisMilliseconds)} ");
            builder.Append(ci, $"| {(aggregate.AverageRealTimeFactor is { } rtf ? rtf.ToString("0.00", ci) : "–")} ");
            builder.Append(ci, $"| {aggregate.AudioFormat ?? "–"} ");
            builder.Append(ci, $"| {aggregate.SuccessCount}/{aggregate.Runs} |");
            builder.AppendLine();
        }

        builder.AppendLine();
        builder.AppendLine($"**Taxa de sucesso global:** {report.Totals.SuccessRate:P0} " +
                           $"({report.Totals.RunsSucceeded}/{report.Totals.RunsTotal} execuções) · " +
                           $"{report.Totals.ProvidersSkipped} provedor(es) pulado(s).");

        var failures = report.Aggregates
            .Where(a => a.Status is not VoiceCloneStatus.Success && !string.IsNullOrWhiteSpace(a.LastErrorMessage))
            .ToArray();

        if (failures.Length > 0)
        {
            builder.AppendLine();
            builder.AppendLine("## Falhas e provedores pulados");
            builder.AppendLine();

            foreach (var failure in failures)
                builder.AppendLine($"- **{failure.DisplayName}** (`{failure.Status}`): {failure.LastErrorMessage}");
        }

        builder.AppendLine();
        builder.AppendLine("---");
        builder.AppendLine();
        builder.AppendLine("_Gerado por VoiceCloneBenchmark (.NET 10)._");

        return builder.ToString();

        // Sem separador de milhar: evita que "1.107" seja lido como 1,107 (ou vice-versa)
        // dependendo da cultura de quem abre o relatório.
        static string Format(double? value)
            => value is null ? "–" : Math.Round(value.Value).ToString("0", CultureInfo.InvariantCulture);
    }

    private static string DescribeStatus(VoiceCloneStatus status) => status switch
    {
        VoiceCloneStatus.Success => "✅ OK",
        VoiceCloneStatus.Failed => "❌ Falha",
        VoiceCloneStatus.Timeout => "⏱ Timeout",
        VoiceCloneStatus.Skipped => "⏭ Pulado",
        VoiceCloneStatus.Disabled => "⚪ Desabilitado",
        VoiceCloneStatus.Cancelled => "🚫 Cancelado",
        _ => status.ToString()
    };
}
