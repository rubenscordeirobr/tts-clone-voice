using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using VoiceCloneBenchmark.Abstractions;
using VoiceCloneBenchmark.Configuration;
using VoiceCloneBenchmark.Models;

namespace VoiceCloneBenchmark.Benchmarking;

/// <summary>
/// Orquestrador do teste simultâneo.
///
/// Como funciona:
///   1. Recebe TODOS os provedores registrados no DI (<c>IEnumerable&lt;IVoiceCloneProvider&gt;</c>) —
///      não conhece nenhuma implementação concreta.
///   2. Aplica os filtros (Enabled, --only, --skip) e a validação de prontidão:
///      API paga sem chave vira <c>Skipped</c>, nunca falha.
///   3. Dispara UMA task por provedor e aguarda com um único <c>Task.WhenAll</c>.
///      Como a classe base já converte qualquer exceção em <c>VoiceCloneResult</c>,
///      nenhuma task falha — um provedor quebrado jamais interrompe os demais.
///   4. Persiste os áudios e devolve o relatório consolidado.
/// </summary>
public sealed class BenchmarkRunner(
    IEnumerable<IVoiceCloneProvider> providers,
    IOptions<BenchmarkOptions> benchmarkOptions,
    ILogger<BenchmarkRunner> logger)
{
    private readonly IReadOnlyList<IVoiceCloneProvider> _providers = providers.ToArray();
    private readonly BenchmarkOptions _options = benchmarkOptions.Value;

    /// <summary>Todos os provedores registrados, na ordem de registro.</summary>
    public IReadOnlyList<IVoiceCloneProvider> AllProviders => _providers;

    /// <summary>Provedores que efetivamente serão executados nesta configuração.</summary>
    public IReadOnlyList<IVoiceCloneProvider> GetSelectedProviders()
        => _providers.Where(PassesFilters).ToArray();

    public async Task<BenchmarkReport> RunAsync(
        BenchmarkInput input,
        string outputDirectory,
        IProgress<BenchmarkProgress>? progress,
        CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(outputDirectory);

        var startedAt = DateTimeOffset.UtcNow;
        var totalStopwatch = Stopwatch.StartNew();

        // Teto global: mesmo que um provedor ignore o próprio timeout, a rodada termina.
        using var globalCts = _options.GlobalTimeoutSeconds > 0
            ? new CancellationTokenSource(TimeSpan.FromSeconds(_options.GlobalTimeoutSeconds))
            : new CancellationTokenSource();

        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, globalCts.Token);
        var token = linkedCts.Token;

        var results = new ConcurrentBag<VoiceCloneResult>();
        var executable = new List<IVoiceCloneProvider>();

        // ---------- Triagem: filtros + prontidão ----------
        foreach (var provider in _providers)
        {
            if (!PassesFilters(provider))
            {
                var reason = provider.IsEnabled
                    ? "Excluído pelos filtros --only/--skip."
                    : "Desabilitado em appsettings.json.";

                var skipped = provider.IsEnabled
                    ? VoiceCloneResult.Skipped(provider.ProviderName, provider.DisplayName, provider.Kind, reason)
                    : VoiceCloneResult.Disabled(provider.ProviderName, provider.DisplayName, provider.Kind);

                results.Add(skipped);
                progress?.Report(new BenchmarkProgress(provider.ProviderName, provider.DisplayName, provider.Kind,
                    BenchmarkPhase.Skipped, 1, _options.RunsPerProvider, skipped));
                continue;
            }

            // A entrada precisa estar disponível ANTES de CheckReadiness: alguns provedores
            // validam pré-requisitos que dependem dela (ex.: transcrição da referência).
            if (provider is IBenchmarkContextAware aware)
                aware.Input = input;

            var readiness = provider.CheckReadiness();

            if (!readiness.IsReady)
            {
                var skipped = VoiceCloneResult.Skipped(
                    provider.ProviderName, provider.DisplayName, provider.Kind,
                    readiness.Reason ?? "Configuração incompleta.");

                results.Add(skipped);
                logger.LogInformation("{Provider} pulado — {Reason}", provider.ProviderName, skipped.ErrorMessage);

                progress?.Report(new BenchmarkProgress(provider.ProviderName, provider.DisplayName, provider.Kind,
                    BenchmarkPhase.Skipped, 1, _options.RunsPerProvider, skipped));
                continue;
            }

            executable.Add(provider);
        }

        if (executable.Count == 0)
        {
            logger.LogWarning("Nenhum provedor pronto para executar. Verifique appsettings.json e as credenciais.");
            totalStopwatch.Stop();

            return BuildReport(input, [.. results], startedAt, totalStopwatch.ElapsedMilliseconds, executable);
        }

        // ---------- Aquecimento opcional (resultados descartados) ----------
        if (_options.WarmupEnabled)
            await RunWarmupAsync(executable, input, progress, token).ConfigureAwait(false);

        // ---------- Execução simultânea ----------
        var runs = Math.Max(1, _options.RunsPerProvider);
        using var throttle = _options.MaxDegreeOfParallelism > 0
            ? new SemaphoreSlim(_options.MaxDegreeOfParallelism, _options.MaxDegreeOfParallelism)
            : null;

        logger.LogInformation(
            "Disparando {Count} provedores em paralelo ({Runs} execução(ões) cada).",
            executable.Count, runs);

        var tasks = executable
            .Select(provider => ExecuteProviderAsync(provider, input, runs, throttle, results, progress, token))
            .ToArray();

        // Ponto central do requisito: TODOS os provedores rodam simultaneamente.
        // Nenhuma task lança — a base converte exceções em resultado — então o WhenAll
        // sempre completa e sempre temos o quadro inteiro.
        await Task.WhenAll(tasks).ConfigureAwait(false);

        totalStopwatch.Stop();

        // ---------- Persistência dos áudios ----------
        var materialized = results.ToArray();
        await SaveAudioFilesAsync(materialized, outputDirectory, CancellationToken.None).ConfigureAwait(false);

        return BuildReport(input, materialized, startedAt, totalStopwatch.ElapsedMilliseconds, executable);
    }

    /// <summary>
    /// Executa um provedor N vezes em sequência. A sequencialidade é intencional:
    /// disparar repetições do MESMO provedor em paralelo mediria concorrência, não latência.
    /// </summary>
    private async Task ExecuteProviderAsync(
        IVoiceCloneProvider provider,
        BenchmarkInput input,
        int runs,
        SemaphoreSlim? throttle,
        ConcurrentBag<VoiceCloneResult> results,
        IProgress<BenchmarkProgress>? progress,
        CancellationToken cancellationToken)
    {
        // Cede o thread imediatamente para que todas as tasks realmente arranquem juntas.
        await Task.Yield();

        if (throttle is not null)
        {
            try
            {
                await throttle.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Cancelado enquanto aguardava vaga: registra e retorna sem lançar.
                // Deixar a exceção escapar derrubaria o Task.WhenAll e perderíamos
                // o relatório parcial dos provedores que já terminaram.
                results.Add(new VoiceCloneResult
                {
                    ProviderName = provider.ProviderName,
                    DisplayName = provider.DisplayName,
                    Kind = provider.Kind,
                    IsSuccess = false,
                    Status = VoiceCloneStatus.Cancelled,
                    ErrorMessage = "Cancelado antes de iniciar (aguardava vaga no limite de paralelismo).",
                    Attempts = 0,
                    StartedAtUtc = DateTimeOffset.UtcNow
                });

                return;
            }
        }

        try
        {
            for (var run = 1; run <= runs; run++)
            {
                if (provider is IBenchmarkContextAware aware)
                {
                    aware.Input = input;
                    aware.CurrentRunNumber = run;
                }

                progress?.Report(new BenchmarkProgress(provider.ProviderName, provider.DisplayName, provider.Kind,
                    BenchmarkPhase.Running, run, runs, null));

                // Defesa em profundidade: mesmo que uma implementação personalizada
                // escape do contrato e lance, o benchmark continua.
                VoiceCloneResult result;
                try
                {
                    result = await provider
                        .GenerateCloneAsync(input.Text, input.ReferenceAudioPath, cancellationToken)
                        .ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    logger.LogError(ex, "{Provider}: exceção escapou do contrato de IVoiceCloneProvider.", provider.ProviderName);

                    result = new VoiceCloneResult
                    {
                        ProviderName = provider.ProviderName,
                        DisplayName = provider.DisplayName,
                        Kind = provider.Kind,
                        IsSuccess = false,
                        Status = cancellationToken.IsCancellationRequested ? VoiceCloneStatus.Cancelled : VoiceCloneStatus.Failed,
                        ErrorMessage = $"Exceção não tratada: {ex.Message}",
                        RunNumber = run,
                        StartedAtUtc = DateTimeOffset.UtcNow
                    };
                }

                results.Add(result);

                progress?.Report(new BenchmarkProgress(provider.ProviderName, provider.DisplayName, provider.Kind,
                    BenchmarkPhase.Completed, run, runs, result));

                if (result.IsSuccess)
                {
                    logger.LogInformation("{Provider} ✓ {Elapsed} ms ({Size} KB)",
                        provider.ProviderName, result.ElapsedMilliseconds, result.AudioSizeBytes / 1024);
                }
                else
                {
                    logger.LogWarning("{Provider} ✗ {Status} — {Error}",
                        provider.ProviderName, result.Status, result.ErrorMessage);
                }

                var isLastRun = run == runs;
                if (!isLastRun && _options.DelayBetweenRunsMilliseconds > 0)
                {
                    try
                    {
                        await Task.Delay(_options.DelayBetweenRunsMilliseconds, cancellationToken).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                }

                if (cancellationToken.IsCancellationRequested)
                    break;
            }
        }
        finally
        {
            throttle?.Release();
        }
    }

    /// <summary>
    /// Rodada de aquecimento com texto curto. Elimina cold start (JIT, handshake TLS,
    /// carga do modelo na GPU) das métricas oficiais. Resultados são descartados.
    /// </summary>
    private async Task RunWarmupAsync(
        IReadOnlyList<IVoiceCloneProvider> executable,
        BenchmarkInput input,
        IProgress<BenchmarkProgress>? progress,
        CancellationToken cancellationToken)
    {
        logger.LogInformation("Aquecendo {Count} provedores…", executable.Count);

        var warmupTasks = executable.Select(async provider =>
        {
            if (provider is IBenchmarkContextAware aware)
            {
                aware.Input = input;
                aware.CurrentRunNumber = 0;
            }

            progress?.Report(new BenchmarkProgress(provider.ProviderName, provider.DisplayName, provider.Kind,
                BenchmarkPhase.WarmingUp, 0, _options.RunsPerProvider, null));

            try
            {
                _ = await provider
                    .GenerateCloneAsync(_options.WarmupText, input.ReferenceAudioPath, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                logger.LogDebug("{Provider}: falha no aquecimento (ignorada) — {Message}", provider.ProviderName, ex.Message);
            }
        });

        await Task.WhenAll(warmupTasks).ConfigureAwait(false);
    }

    /// <summary>
    /// Grava os áudios como <c>{ProviderName}_output.{ext}</c> e, quando há repetições,
    /// <c>{ProviderName}_run{N}_output.{ext}</c>. Corpos de erro vão para <c>_errors/</c>.
    /// </summary>
    private async Task SaveAudioFilesAsync(
        IReadOnlyList<VoiceCloneResult> results,
        string outputDirectory,
        CancellationToken cancellationToken)
    {
        foreach (var result in results)
        {
            if (result.IsSuccess && result.AudioBytes is { Length: > 0 })
            {
                var extension = result.AudioFormat.StartsWith('.') ? result.AudioFormat : "." + result.AudioFormat;

                var fileName = result.RunNumber <= 1
                    ? $"{Sanitize(result.ProviderName)}_output{extension}"
                    : $"{Sanitize(result.ProviderName)}_run{result.RunNumber}_output{extension}";

                var path = Path.Combine(outputDirectory, fileName);

                try
                {
                    await File.WriteAllBytesAsync(path, result.AudioBytes, cancellationToken).ConfigureAwait(false);
                    result.OutputFilePath = path;
                }
                catch (Exception ex)
                {
                    logger.LogError(ex, "Falha ao salvar o áudio de {Provider} em '{Path}'.", result.ProviderName, path);
                }

                continue;
            }

            if (!_options.SaveErrorResponses || result.Status is VoiceCloneStatus.Skipped or VoiceCloneStatus.Disabled)
                continue;

            await SaveErrorDetailAsync(result, outputDirectory, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task SaveErrorDetailAsync(VoiceCloneResult result, string outputDirectory, CancellationToken cancellationToken)
    {
        try
        {
            var errorsDirectory = Path.Combine(outputDirectory, "_errors");
            Directory.CreateDirectory(errorsDirectory);

            var suffix = result.RunNumber <= 1 ? string.Empty : $"_run{result.RunNumber}";
            var path = Path.Combine(errorsDirectory, $"{Sanitize(result.ProviderName)}{suffix}_error.txt");

            var content = new System.Text.StringBuilder()
                .AppendLine($"Provedor : {result.ProviderName} ({result.DisplayName})")
                .AppendLine($"Tipo     : {result.Kind}")
                .AppendLine($"Status   : {result.Status}")
                .AppendLine($"HTTP     : {result.HttpStatusCode?.ToString() ?? "-"}")
                .AppendLine($"Tempo    : {result.ElapsedMilliseconds} ms")
                .AppendLine($"Tentativas: {result.Attempts}")
                .AppendLine()
                .AppendLine("Erro:")
                .AppendLine(result.ErrorMessage ?? "(sem mensagem)");

            if (result.Metadata.TryGetValue("responseBody", out var body))
                content.AppendLine().AppendLine("Corpo da resposta:").AppendLine(body);

            await File.WriteAllTextAsync(path, content.ToString(), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            logger.LogDebug("Não foi possível gravar o detalhe de erro de {Provider} — {Message}", result.ProviderName, ex.Message);
        }
    }

    // -----------------------------------------------------------------------------
    // Filtros e relatório
    // -----------------------------------------------------------------------------

    private bool PassesFilters(IVoiceCloneProvider provider)
    {
        if (!provider.IsEnabled)
            return false;

        if (_options.OnlyProviders.Count > 0 &&
            !_options.OnlyProviders.Any(p => string.Equals(p.Trim(), provider.ProviderName, StringComparison.OrdinalIgnoreCase)))
            return false;

        if (_options.SkipProviders.Any(p => string.Equals(p.Trim(), provider.ProviderName, StringComparison.OrdinalIgnoreCase)))
            return false;

        return true;
    }

    private BenchmarkReport BuildReport(
        BenchmarkInput input,
        IReadOnlyList<VoiceCloneResult> results,
        DateTimeOffset startedAt,
        long totalElapsedMs,
        IReadOnlyList<IVoiceCloneProvider> executed)
    {
        // Preserva a ordem de registro dos provedores no relatório, independentemente
        // da ordem (aleatória) em que as tasks terminaram.
        var order = _providers
            .Select((p, index) => (p.ProviderName, index))
            .ToDictionary(x => x.ProviderName, x => x.index, StringComparer.OrdinalIgnoreCase);

        var ordered = results
            .OrderBy(r => order.TryGetValue(r.ProviderName, out var index) ? index : int.MaxValue)
            .ThenBy(r => r.RunNumber)
            .ToArray();

        var aggregates = ordered
            .GroupBy(r => r.ProviderName, StringComparer.OrdinalIgnoreCase)
            .Select(group => ProviderAggregate.FromResults([.. group]))
            .OrderBy(a => order.TryGetValue(a.ProviderName, out var index) ? index : int.MaxValue)
            .ToArray();

        // Ranking por latência média entre os que tiveram ao menos um sucesso.
        var rank = 1;
        foreach (var aggregate in aggregates.Where(a => a.AverageMilliseconds is not null).OrderBy(a => a.AverageMilliseconds))
            aggregate.Rank = rank++;

        var successes = ordered.Where(r => r.IsSuccess).ToArray();
        var attempted = ordered.Where(r => r.Status is not (VoiceCloneStatus.Skipped or VoiceCloneStatus.Disabled)).ToArray();
        var fastest = aggregates.Where(a => a.MinMilliseconds is not null).MinBy(a => a.MinMilliseconds);
        var slowest = aggregates.Where(a => a.MaxMilliseconds is not null).MaxBy(a => a.MaxMilliseconds);

        return new BenchmarkReport
        {
            BenchmarkId = $"vcbench-{startedAt:yyyyMMdd-HHmmss}",
            StartedAtUtc = startedAt,
            FinishedAtUtc = startedAt.AddMilliseconds(totalElapsedMs),
            TotalElapsedMilliseconds = totalElapsedMs,
            Environment = new BenchmarkEnvironmentInfo
            {
                MachineName = System.Environment.MachineName,
                OperatingSystem = System.Runtime.InteropServices.RuntimeInformation.OSDescription,
                RuntimeVersion = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription,
                ProcessArchitecture = System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString(),
                ProcessorCount = System.Environment.ProcessorCount
            },
            Input = new BenchmarkInputInfo
            {
                ReferenceAudioPath = input.ReferenceAudioPath,
                ReferenceAudioSizeBytes = input.ReferenceAudioSizeBytes,
                ReferenceDurationSeconds = input.ReferenceDurationSeconds,
                ReferenceAudioFormat = input.ReferenceAudioFormat,
                ReferenceTranscript = input.ReferenceTranscript,
                PromptTextPath = input.PromptTextPath,
                TextCharacterCount = input.TextCharacterCount,
                TextWordCount = input.TextWordCount,
                Text = input.Text
            },
            Settings = new BenchmarkSettingsInfo
            {
                RunsPerProvider = Math.Max(1, _options.RunsPerProvider),
                MaxDegreeOfParallelism = _options.MaxDegreeOfParallelism,
                WarmupEnabled = _options.WarmupEnabled,
                Language = _options.Language,
                ExecutedProviders = executed.Select(p => p.ProviderName).ToArray(),
                SkippedProviders = aggregates
                    .Where(a => a.Status is VoiceCloneStatus.Skipped or VoiceCloneStatus.Disabled)
                    .Select(a => a.ProviderName)
                    .ToArray()
            },
            Totals = new BenchmarkTotals
            {
                ProvidersRegistered = _providers.Count,
                ProvidersExecuted = executed.Count,
                ProvidersSkipped = _providers.Count - executed.Count,
                RunsTotal = attempted.Length,
                RunsSucceeded = successes.Length,
                RunsFailed = attempted.Length - successes.Length,
                SuccessRate = attempted.Length == 0 ? 0 : Math.Round((double)successes.Length / attempted.Length, 4),
                FastestProvider = fastest?.ProviderName,
                FastestMilliseconds = fastest?.MinMilliseconds,
                SlowestProvider = slowest?.ProviderName,
                SlowestMilliseconds = slowest?.MaxMilliseconds
            },
            Aggregates = aggregates,
            Results = ordered
        };
    }

    /// <summary>Remove caracteres inválidos para nome de arquivo (defesa contra chaves customizadas).</summary>
    private static string Sanitize(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        return string.Concat(name.Select(c => invalid.Contains(c) ? '_' : c));
    }
}
