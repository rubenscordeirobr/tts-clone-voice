using System.Globalization;
using Microsoft.Extensions.Options;
using Spectre.Console;
using VoiceCloneBenchmark.Abstractions;
using VoiceCloneBenchmark.Configuration;
using VoiceCloneBenchmark.Models;

namespace VoiceCloneBenchmark.Benchmarking;

/// <summary>
/// Camada de apresentação em console usando Spectre.Console.
/// Detecta terminais não interativos (pipe, CI, redirecionamento) e degrada para
/// saída textual simples — o benchmark continua utilizável em pipeline.
/// </summary>
public sealed class ConsoleDashboard(IOptions<BenchmarkOptions> options)
{
    private readonly BenchmarkOptions _options = options.Value;

    private static bool IsInteractive =>
        AnsiConsole.Profile.Capabilities.Interactive && !Console.IsOutputRedirected;

    // -----------------------------------------------------------------------------
    // Cabeçalho
    // -----------------------------------------------------------------------------

    public void ShowHeader(BenchmarkInput input, IReadOnlyList<IVoiceCloneProvider> selected, IReadOnlyList<IVoiceCloneProvider> all, string outputDirectory)
    {
        AnsiConsole.Write(new FigletText("VoiceClone").Color(Color.DeepSkyBlue1));
        AnsiConsole.Write(new Rule("[bold]Benchmark de Clonagem de Voz Zero-Shot[/]").RuleStyle("grey").LeftJustified());
        AnsiConsole.WriteLine();

        var grid = new Grid()
            .AddColumn(new GridColumn().NoWrap().PadRight(2))
            .AddColumn();

        grid.AddRow("[grey]Referência[/]",
            $"{Markup.Escape(Path.GetFileName(input.ReferenceAudioPath))} " +
            $"[grey]({input.ReferenceAudioSizeBytes / 1024:N0} KB" +
            (input.ReferenceDurationSeconds is { } d ? $", {d.ToString("0.0", CultureInfo.InvariantCulture)}s" : string.Empty) + ")[/]");

        grid.AddRow("[grey]Transcrição[/]", input.ReferenceTranscript is null
            ? "[yellow]ausente[/] [grey](recomendada para F5-TTS / CosyVoice2 / GPT-SoVITS)[/]"
            : $"[green]presente[/] [grey]({input.ReferenceTranscript.Length} caracteres)[/]");

        grid.AddRow("[grey]Texto[/]", $"{input.TextCharacterCount} caracteres / {input.TextWordCount} palavras");
        grid.AddRow("[grey]Idioma[/]", Markup.Escape(_options.Language));
        grid.AddRow("[grey]Execuções[/]", $"{Math.Max(1, _options.RunsPerProvider)} por provedor" +
                                          (_options.WarmupEnabled ? " [grey](+ aquecimento)[/]" : string.Empty));
        grid.AddRow("[grey]Paralelismo[/]", _options.MaxDegreeOfParallelism > 0
            ? $"limitado a {_options.MaxDegreeOfParallelism} simultâneos"
            : "[green]todos simultâneos[/]");
        grid.AddRow("[grey]Provedores[/]", $"[green]{selected.Count}[/] de {all.Count} registrados");
        grid.AddRow("[grey]Saída[/]", Markup.Escape(outputDirectory));

        AnsiConsole.Write(new Panel(grid)
            .Header("[bold]Configuração da rodada[/]")
            .Border(BoxBorder.Rounded)
            .BorderColor(Color.Grey35));

        AnsiConsole.WriteLine();
    }

    // -----------------------------------------------------------------------------
    // Progresso ao vivo
    // -----------------------------------------------------------------------------

    /// <summary>
    /// Executa <paramref name="run"/> exibindo uma barra por provedor.
    /// Em terminal não interativo, apenas executa e imprime linhas de log.
    /// </summary>
    public async Task<BenchmarkReport> RunWithProgressAsync(
        IReadOnlyList<IVoiceCloneProvider> providers,
        Func<IProgress<BenchmarkProgress>, Task<BenchmarkReport>> run)
    {
        if (!IsInteractive)
        {
            var plainProgress = new Progress<BenchmarkProgress>(PrintPlainProgress);
            return await run(plainProgress).ConfigureAwait(false);
        }

        var runs = Math.Max(1, _options.RunsPerProvider);

        return await AnsiConsole.Progress()
            .AutoClear(false)
            .HideCompleted(false)
            .Columns(
                new TaskDescriptionColumn { Alignment = Justify.Left },
                new ProgressBarColumn { Width = 24 },
                new PercentageColumn(),
                new ElapsedTimeColumn(),
                new SpinnerColumn(Spinner.Known.Dots))
            .StartAsync(async context =>
            {
                var tasks = new Dictionary<string, ProgressTask>(StringComparer.OrdinalIgnoreCase);
                var gate = new Lock();

                foreach (var provider in providers)
                {
                    var task = context.AddTask(
                        FormatTaskLabel(provider.DisplayName, provider.Kind, "aguardando"),
                        autoStart: false,
                        maxValue: runs);

                    tasks[provider.ProviderName] = task;
                }

                var progress = new Progress<BenchmarkProgress>(update =>
                {
                    lock (gate)
                    {
                        if (!tasks.TryGetValue(update.ProviderName, out var task))
                            return;

                        switch (update.Phase)
                        {
                            case BenchmarkPhase.WarmingUp:
                                task.StartTask();
                                task.Description = FormatTaskLabel(update.DisplayName, update.Kind, "[grey]aquecendo…[/]");
                                break;

                            case BenchmarkPhase.Running:
                                task.StartTask();
                                task.Description = FormatTaskLabel(update.DisplayName, update.Kind,
                                    runs > 1 ? $"[grey]execução {update.RunNumber}/{runs}…[/]" : "[grey]gerando…[/]");
                                break;

                            case BenchmarkPhase.Completed:
                                task.Increment(1);
                                task.Description = FormatTaskLabel(update.DisplayName, update.Kind,
                                    DescribeCompletion(update.Result));

                                if (task.Value >= task.MaxValue)
                                    task.StopTask();
                                break;

                            case BenchmarkPhase.Skipped:
                                task.Description = FormatTaskLabel(update.DisplayName, update.Kind, "[grey]pulado[/]");
                                task.Value = task.MaxValue;
                                task.StopTask();
                                break;
                        }
                    }
                });

                return await run(progress).ConfigureAwait(false);
            })
            .ConfigureAwait(false);
    }

    private static string FormatTaskLabel(string displayName, ProviderKind kind, string state)
    {
        var badge = kind == ProviderKind.Cloud ? "[blue]☁[/]" : "[magenta]🐳[/]";
        var name = Markup.Escape(displayName).PadRight(34);
        return $"{badge} {name} {state}";
    }

    private static string DescribeCompletion(VoiceCloneResult? result) => result switch
    {
        null => string.Empty,
        { IsSuccess: true } r => $"[green]✓ {Ms(r.ElapsedMilliseconds)} ms[/]",
        { Status: VoiceCloneStatus.Timeout } => "[yellow]⏱ timeout[/]",
        { Status: VoiceCloneStatus.Cancelled } => "[grey]🚫 cancelado[/]",
        _ => "[red]✗ falha[/]"
    };

    private static void PrintPlainProgress(BenchmarkProgress update)
    {
        if (update.Phase != BenchmarkPhase.Completed || update.Result is null)
            return;

        var result = update.Result;
        var status = result.IsSuccess ? "OK  " : "FAIL";
        Console.WriteLine($"[{status}] {result.ProviderName,-14} {Ms(result.ElapsedMilliseconds),7} ms  {result.ErrorMessage}");
    }

    // -----------------------------------------------------------------------------
    // Relatório final
    // -----------------------------------------------------------------------------

    public void RenderReport(BenchmarkReport report, string outputDirectory)
    {
        AnsiConsole.WriteLine();
        AnsiConsole.Write(new Rule("[bold]Resultado[/]").RuleStyle("grey").LeftJustified());
        AnsiConsole.WriteLine();

        RenderResultsTable(report);
        RenderLatencyChart(report);
        RenderFailures(report);
        RenderSummary(report, outputDirectory);
    }

    /// <summary>
    /// Tabela adaptativa: em terminais estreitos as colunas secundárias são omitidas
    /// em vez de quebrarem o texto e tornarem o relatório ilegível.
    /// </summary>
    private static void RenderResultsTable(BenchmarkReport report)
    {
        var width = AnsiConsole.Profile.Width;
        var showPercentiles = report.Settings.RunsPerProvider > 1 && width >= 110;
        var showBreakdown = width >= 100;   // Prep / Síntese
        var showAudioInfo = width >= 120;   // Áudio / RTF
        var showFileName = width >= 140;

        var table = new Table()
            .Border(TableBorder.Rounded)
            .BorderColor(Color.Grey35)
            .Title("[bold]Provedores de clonagem de voz[/]");

        table.AddColumn(new TableColumn("[grey]#[/]").RightAligned().Width(3));
        table.AddColumn(new TableColumn("[bold]Provedor[/]").NoWrap());
        table.AddColumn(new TableColumn("[grey]Tipo[/]").Centered().NoWrap());
        table.AddColumn(new TableColumn("[grey]Status[/]").Centered().NoWrap());
        table.AddColumn(new TableColumn("[bold]ms[/]").RightAligned().NoWrap());

        if (showPercentiles)
        {
            table.AddColumn(new TableColumn("[grey]min[/]").RightAligned().NoWrap());
            table.AddColumn(new TableColumn("[grey]p95[/]").RightAligned().NoWrap());
        }

        if (showBreakdown)
        {
            table.AddColumn(new TableColumn("[grey]prep[/]").RightAligned().NoWrap());
            table.AddColumn(new TableColumn("[grey]síntese[/]").RightAligned().NoWrap());
        }

        if (showAudioInfo)
        {
            table.AddColumn(new TableColumn("[grey]Áudio[/]").RightAligned().NoWrap());
            table.AddColumn(new TableColumn("[grey]RTF[/]").RightAligned().NoWrap());
        }

        table.AddColumn(new TableColumn("[grey]OK[/]").Centered().NoWrap());

        if (showFileName)
            table.AddColumn(new TableColumn("[grey]Arquivo[/]").NoWrap());

        foreach (var aggregate in report.Aggregates)
        {
            var cells = new List<string>
            {
                aggregate.Rank switch
                {
                    1 => "[bold gold1]1[/]",
                    2 => "[bold silver]2[/]",
                    3 => "[bold orange3]3[/]",
                    { } r => r.ToString(CultureInfo.InvariantCulture),
                    null => "[grey]–[/]"
                },
                Markup.Escape(Shorten(aggregate.DisplayName, showFileName ? 36 : 26)),
                aggregate.Kind == ProviderKind.Cloud ? "[blue]☁[/]" : "[magenta]🐳[/]",
                RenderStatus(aggregate.Status),
                RenderLatency(aggregate.AverageMilliseconds, aggregate.Rank)
            };

            if (showPercentiles)
            {
                cells.Add(Dim(aggregate.MinMilliseconds));
                cells.Add(Dim(aggregate.P95Milliseconds));
            }

            if (showBreakdown)
            {
                cells.Add(Dim(aggregate.AveragePreparationMilliseconds));
                cells.Add(Dim(aggregate.AverageSynthesisMilliseconds));
            }

            if (showAudioInfo)
            {
                cells.Add(aggregate.AverageAudioDurationSeconds is { } seconds
                    ? $"[grey]{seconds.ToString("0.0", CultureInfo.InvariantCulture)}s[/]"
                    : "[grey]–[/]");
                cells.Add(aggregate.AverageRealTimeFactor is { } rtf ? RenderRealTimeFactor(rtf) : "[grey]–[/]");
            }

            cells.Add(aggregate.Runs == 0 ? "[grey]–[/]" : $"{aggregate.SuccessCount}/{aggregate.Runs}");

            if (showFileName)
            {
                cells.Add(aggregate.FirstOutputFilePath is null
                    ? "[grey]–[/]"
                    : $"[grey]{Markup.Escape(Path.GetFileName(aggregate.FirstOutputFilePath))}[/]");
            }

            table.AddRow(cells.ToArray());
        }

        AnsiConsole.Write(table);

        if (!showFileName)
            AnsiConsole.MarkupLine("[grey]Colunas omitidas por largura do terminal — o relatório completo está em summary_report.md.[/]");
    }

    private static string Shorten(string value, int maxLength)
        => value.Length <= maxLength ? value : value[..(maxLength - 1)] + "…";

    private static void RenderLatencyChart(BenchmarkReport report)
    {
        var successful = report.Aggregates
            .Where(a => a.AverageMilliseconds is > 0)
            .OrderBy(a => a.AverageMilliseconds)
            .ToArray();

        if (successful.Length < 2)
            return;

        var chart = new BarChart()
            .Width(72)
            .Label("[bold]Latência média por provedor (ms)[/]")
            .CenterLabel();

        var palette = new[] { Color.Green, Color.SpringGreen3, Color.Yellow, Color.Orange1, Color.Red3 };

        for (var i = 0; i < successful.Length; i++)
        {
            var aggregate = successful[i];
            var colorIndex = Math.Min(palette.Length - 1, i * palette.Length / successful.Length);

            chart.AddItem(
                Markup.Escape(aggregate.DisplayName),
                Math.Round(aggregate.AverageMilliseconds!.Value),
                palette[colorIndex]);
        }

        AnsiConsole.WriteLine();
        AnsiConsole.Write(chart);
    }

    private static void RenderFailures(BenchmarkReport report)
    {
        var problems = report.Aggregates
            .Where(a => a.Status is not VoiceCloneStatus.Success && !string.IsNullOrWhiteSpace(a.LastErrorMessage))
            .ToArray();

        if (problems.Length == 0)
            return;

        AnsiConsole.WriteLine();

        var tree = new Tree("[bold]Detalhes de falhas e provedores pulados[/]").Style("grey");

        foreach (var problem in problems)
        {
            var color = problem.Status switch
            {
                VoiceCloneStatus.Skipped or VoiceCloneStatus.Disabled => "grey",
                VoiceCloneStatus.Timeout => "yellow",
                _ => "red"
            };

            tree.AddNode($"[{color}]{Markup.Escape(problem.DisplayName)}[/] [grey]({problem.Status})[/]")
                .AddNode($"[grey]{Markup.Escape(TruncateForConsole(problem.LastErrorMessage!))}[/]");
        }

        AnsiConsole.Write(tree);
    }

    private void RenderSummary(BenchmarkReport report, string outputDirectory)
    {
        AnsiConsole.WriteLine();

        var totals = report.Totals;
        var successColor = totals.SuccessRate switch
        {
            >= 0.8 => "green",
            >= 0.5 => "yellow",
            _ => "red"
        };

        var grid = new Grid().AddColumn(new GridColumn().NoWrap().PadRight(2)).AddColumn();

        grid.AddRow("[grey]Duração da rodada[/]",
            $"[bold]{Ms(report.TotalElapsedMilliseconds)} ms[/] [grey](execução simultânea — equivale ao provedor mais lento)[/]");
        grid.AddRow("[grey]Taxa de sucesso[/]",
            $"[{successColor}]{totals.SuccessRate:P0}[/] [grey]({totals.RunsSucceeded}/{totals.RunsTotal} execuções)[/]");
        grid.AddRow("[grey]Provedores[/]",
            $"[green]{totals.ProvidersExecuted}[/] executados · [grey]{totals.ProvidersSkipped} pulados/desabilitados de {totals.ProvidersRegistered}[/]");

        if (totals.FastestProvider is not null)
            grid.AddRow("[grey]Mais rápido[/]", $"[bold green]{Markup.Escape(totals.FastestProvider)}[/] [grey]({Ms(totals.FastestMilliseconds ?? 0)} ms)[/]");

        if (totals.SlowestProvider is not null)
            grid.AddRow("[grey]Mais lento[/]", $"[bold]{Markup.Escape(totals.SlowestProvider)}[/] [grey]({Ms(totals.SlowestMilliseconds ?? 0)} ms)[/]");

        grid.AddRow("[grey]Arquivos[/]", $"[link]{Markup.Escape(outputDirectory)}[/]");
        grid.AddRow("[grey]Relatório[/]", "[grey]summary_report.json" + (_options.WriteMarkdownReport ? " · summary_report.md" : string.Empty) + "[/]");

        AnsiConsole.Write(new Panel(grid)
            .Header("[bold]Resumo[/]")
            .Border(BoxBorder.Rounded)
            .BorderColor(Color.Grey35));
    }

    public static void ShowProviderList(IReadOnlyList<IVoiceCloneProvider> providers)
    {
        var table = new Table().Border(TableBorder.Rounded).Title("[bold]Provedores registrados[/]");
        table.AddColumn("[bold]Chave[/]");
        table.AddColumn("[grey]Nome[/]");
        table.AddColumn(new TableColumn("[grey]Tipo[/]").Centered());
        table.AddColumn(new TableColumn("[grey]Habilitado[/]").Centered());
        table.AddColumn("[grey]Prontidão[/]");

        foreach (var provider in providers)
        {
            var readiness = provider.CheckReadiness();

            table.AddRow(
                $"[bold]{Markup.Escape(provider.ProviderName)}[/]",
                Markup.Escape(provider.DisplayName),
                provider.Kind == ProviderKind.Cloud ? "[blue]☁ cloud[/]" : "[magenta]🐳 local[/]",
                provider.IsEnabled ? "[green]sim[/]" : "[grey]não[/]",
                readiness.IsReady
                    ? "[green]pronto[/]"
                    : $"[yellow]{Markup.Escape(TruncateForConsole(readiness.Reason ?? "não configurado"))}[/]");
        }

        AnsiConsole.Write(table);
    }

    public static void ShowError(string title, Exception exception)
    {
        AnsiConsole.WriteLine();
        AnsiConsole.Write(new Panel($"[red]{Markup.Escape(exception.Message)}[/]")
            .Header($"[bold red]{Markup.Escape(title)}[/]")
            .Border(BoxBorder.Rounded)
            .BorderColor(Color.Red));
    }

    // -----------------------------------------------------------------------------

    private static string RenderStatus(VoiceCloneStatus status) => status switch
    {
        VoiceCloneStatus.Success => "[green]✓ OK[/]",
        VoiceCloneStatus.Failed => "[red]✗ falha[/]",
        VoiceCloneStatus.Timeout => "[yellow]⏱ timeout[/]",
        VoiceCloneStatus.Skipped => "[grey]⏭ pulado[/]",
        VoiceCloneStatus.Disabled => "[grey]⚪ off[/]",
        VoiceCloneStatus.Cancelled => "[grey]🚫 cancel.[/]",
        _ => status.ToString()
    };

    /// <summary>
    /// Milissegundos SEM separador de milhar: "1.107" seria lido como 1107 em pt-BR
    /// e como 1,107 em en-US. Em um relatório de latência essa ambiguidade é inaceitável.
    /// </summary>
    private static string Ms(double value) => Math.Round(value).ToString("0", CultureInfo.InvariantCulture);

    private static string RenderLatency(double? value, int? rank)
    {
        if (value is null)
            return "[grey]–[/]";

        var formatted = Ms(value.Value);
        return rank == 1 ? $"[bold green]{formatted}[/]" : formatted;
    }

    private static string Dim(double? value)
        => value is null ? "[grey]–[/]" : $"[grey]{Ms(value.Value)}[/]";

    /// <summary>RTF &lt; 1 significa geração mais rápida que o tempo real — o ideal.</summary>
    private static string RenderRealTimeFactor(double rtf)
    {
        var color = rtf switch
        {
            < 0.5 => "green",
            < 1.0 => "springgreen3",
            < 2.0 => "yellow",
            _ => "orange1"
        };

        return $"[{color}]{rtf.ToString("0.00", CultureInfo.InvariantCulture)}×[/]";
    }

    private static string TruncateForConsole(string value)
        => value.Length <= 160 ? value : value[..160] + "…";
}
