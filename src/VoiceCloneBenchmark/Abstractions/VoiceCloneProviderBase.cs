using System.Diagnostics;
using System.Net;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using VoiceCloneBenchmark.Configuration;
using VoiceCloneBenchmark.Infrastructure;
using VoiceCloneBenchmark.Models;

namespace VoiceCloneBenchmark.Abstractions;

/// <summary>
/// Classe base de todos os provedores. Concentra tudo o que não deve ser reescrito 12 vezes:
///
///   • cronometragem (total, preparação e síntese);
///   • timeout por provedor via <see cref="CancellationTokenSource"/> encadeado
///     (o <c>HttpClient.Timeout</c> fica infinito para que o cancelamento seja nosso e a
///      latência medida seja exata);
///   • conversão de QUALQUER exceção em <see cref="VoiceCloneResult"/> — é isso que garante
///     que um provedor quebrado não derrube o <c>Task.WhenAll</c> dos demais;
///   • retentativas opcionais com backoff exponencial;
///   • detecção do formato real do áudio e cálculo do Real-Time Factor.
///
/// A implementação concreta só precisa escrever <see cref="ExecuteAsync"/>.
/// </summary>
public abstract class VoiceCloneProviderBase<TOptions> : IVoiceCloneProvider, IBenchmarkContextAware
    where TOptions : ProviderOptions
{
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IOptionsMonitor<TOptions> _optionsMonitor;

    protected VoiceCloneProviderBase(
        IHttpClientFactory httpClientFactory,
        IOptionsMonitor<TOptions> optionsMonitor,
        IOptions<BenchmarkOptions> benchmarkOptions,
        ILogger logger)
    {
        _httpClientFactory = httpClientFactory;
        _optionsMonitor = optionsMonitor;
        Benchmark = benchmarkOptions.Value;
        Logger = logger;
    }

    /// <inheritdoc />
    public abstract string ProviderName { get; }

    /// <inheritdoc />
    public virtual string DisplayName => string.IsNullOrWhiteSpace(Options.DisplayName) ? ProviderName : Options.DisplayName!;

    /// <inheritdoc />
    public abstract ProviderKind Kind { get; }

    /// <inheritdoc />
    public bool IsEnabled => Options.Enabled;

    /// <summary>Opções tipadas do provedor, relidas a cada acesso (suporta reload de configuração).</summary>
    protected TOptions Options => _optionsMonitor.Get(ProviderName);

    /// <summary>Configuração global do benchmark.</summary>
    protected BenchmarkOptions Benchmark { get; }

    protected ILogger Logger { get; }

    /// <summary>Formato esperado quando o servidor não informa um <c>Content-Type</c> confiável.</summary>
    protected virtual string DefaultAudioFormat => AudioFormats.Normalize(Options.OutputFormat);

    /// <summary>
    /// Entrada da execução, injetada pelo runner antes de disparar as tasks.
    /// Evita reler o WAV do disco uma vez por provedor.
    /// </summary>
    public BenchmarkInput? Input { get; set; }

    /// <summary>Índice da repetição corrente (1-based), preenchido pelo runner.</summary>
    public int CurrentRunNumber { get; set; } = 1;

    /// <summary>
    /// Cliente HTTP nomeado deste provedor, criado pelo <see cref="IHttpClientFactory"/>.
    /// Nunca instancie <c>HttpClient</c> diretamente: com 12 provedores × N execuções
    /// isso levaria a socket exhaustion e a portas em TIME_WAIT.
    /// </summary>
    protected HttpClient CreateClient() => _httpClientFactory.CreateClient(ProviderName);

    /// <summary>Cria um cliente nomeado alternativo (usado por provedores com dois hosts, ex.: Resemble).</summary>
    protected HttpClient CreateClient(string name) => _httpClientFactory.CreateClient(name);

    /// <inheritdoc />
    public virtual ProviderReadiness CheckReadiness()
    {
        if (!Options.Enabled)
            return ProviderReadiness.NotReady("Desabilitado em appsettings.json.");

        if (!Options.HasBaseUrl)
            return ProviderReadiness.MissingBaseUrl($"Providers:{ProviderName}:BaseUrl");

        if (!Uri.TryCreate(Options.BaseUrl, UriKind.Absolute, out _))
            return ProviderReadiness.NotReady($"BaseUrl inválida: '{Options.BaseUrl}'.");

        // Regra do enunciado: API paga sem chave é PULADA, não é falha.
        if (Kind == ProviderKind.Cloud && !Options.HasApiKey)
            return ProviderReadiness.MissingApiKey($"Providers:{ProviderName}:ApiKey");

        return ValidateSpecificConfiguration();
    }

    /// <summary>Validações adicionais do provedor concreto (ex.: PlayHT exige UserId).</summary>
    protected virtual ProviderReadiness ValidateSpecificConfiguration() => ProviderReadiness.Ready;

    /// <inheritdoc />
    public async Task<VoiceCloneResult> GenerateCloneAsync(string text, string referenceAudioPath, CancellationToken cancellationToken)
    {
        var readiness = CheckReadiness();
        if (!readiness.IsReady)
        {
            return Options.Enabled
                ? VoiceCloneResult.Skipped(ProviderName, DisplayName, Kind, readiness.Reason ?? "Configuração incompleta.")
                : VoiceCloneResult.Disabled(ProviderName, DisplayName, Kind);
        }

        var input = Input ?? throw new InvalidOperationException(
            $"{ProviderName}: a entrada do benchmark não foi injetada. O provedor precisa ser executado pelo BenchmarkRunner.");

        var timeout = Options.ResolveTimeout(Benchmark);
        var maxAttempts = Math.Max(1, Options.MaxAttempts);
        var startedAt = DateTimeOffset.UtcNow;

        var attempt = 0;
        ProviderException? lastProviderError = null;
        Exception? lastUnexpectedError = null;
        var stopwatch = Stopwatch.StartNew();
        CloneRequestContext context = new(text, referenceAudioPath, input, stopwatch);

        while (attempt < maxAttempts)
        {
            attempt++;

            // Cada tentativa recebe seu próprio orçamento de tempo, encadeado ao token global.
            using var timeoutCts = new CancellationTokenSource(timeout);
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);

            try
            {
                context = new CloneRequestContext(text, referenceAudioPath, input, stopwatch);

                var audio = await ExecuteAsync(context, linkedCts.Token).ConfigureAwait(false);
                stopwatch.Stop();

                return BuildSuccess(context, audio, attempt, startedAt, stopwatch.ElapsedMilliseconds);
            }
            catch (OperationCanceledException) when (timeoutCts.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
            {
                stopwatch.Stop();
                Logger.LogWarning("{Provider}: timeout após {Timeout}s.", ProviderName, timeout.TotalSeconds);

                return BuildFailure(
                    context, VoiceCloneStatus.Timeout, attempt, startedAt, stopwatch.ElapsedMilliseconds,
                    $"Timeout de {timeout.TotalSeconds:0}s excedido.", null);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                stopwatch.Stop();

                return BuildFailure(
                    context, VoiceCloneStatus.Cancelled, attempt, startedAt, stopwatch.ElapsedMilliseconds,
                    "Execução cancelada (Ctrl+C ou timeout global do benchmark).", null);
            }
            catch (ProviderException ex)
            {
                lastProviderError = ex;
                Logger.LogWarning("{Provider}: tentativa {Attempt}/{Max} falhou — {Message}", ProviderName, attempt, maxAttempts, ex.Message);

                if (attempt >= maxAttempts || !IsRetryable(ex.StatusCode))
                    break;
            }
            catch (HttpRequestException ex)
            {
                lastUnexpectedError = ex;
                Logger.LogWarning("{Provider}: falha de rede na tentativa {Attempt}/{Max} — {Message}", ProviderName, attempt, maxAttempts, ex.Message);

                if (attempt >= maxAttempts)
                    break;
            }
            catch (Exception ex)
            {
                // Qualquer coisa inesperada é contida aqui: o Task.WhenAll do runner nunca vê exceção.
                lastUnexpectedError = ex;
                Logger.LogError(ex, "{Provider}: erro inesperado.", ProviderName);
                break;
            }

            await DelayBeforeRetryAsync(attempt, cancellationToken).ConfigureAwait(false);
        }

        stopwatch.Stop();

        var message = lastProviderError?.Message
                      ?? DescribeException(lastUnexpectedError)
                      ?? "Falha desconhecida.";

        return BuildFailure(
            context, VoiceCloneStatus.Failed, attempt, startedAt, stopwatch.ElapsedMilliseconds,
            message, lastProviderError?.ResponseBody);
    }

    /// <summary>
    /// Implementação concreta da clonagem. Deve lançar <see cref="ProviderException"/> em erros
    /// de protocolo — a base cuida de timing, retentativa e conversão para <c>VoiceCloneResult</c>.
    /// </summary>
    protected abstract Task<ProviderAudio> ExecuteAsync(CloneRequestContext context, CancellationToken cancellationToken);

    // -----------------------------------------------------------------------------
    // Auxiliares para as implementações
    // -----------------------------------------------------------------------------

    /// <summary>Combina a BaseUrl configurada com um caminho relativo, sem barras duplicadas.</summary>
    protected string BuildUrl(string path)
    {
        var baseUrl = (Options.BaseUrl ?? string.Empty).TrimEnd('/');
        return string.IsNullOrWhiteSpace(path) ? baseUrl : $"{baseUrl}/{path.TrimStart('/')}";
    }

    /// <summary>Idioma efetivo do provedor.</summary>
    protected string Language => Options.ResolveLanguage(Benchmark);

    /// <summary>Nome único e determinístico para vozes temporárias criadas nas APIs pagas.</summary>
    protected string BuildTemporaryVoiceName()
        => $"vcbench-{ProviderName.ToLowerInvariant()}-{DateTime.UtcNow:yyyyMMddHHmmss}-{Random.Shared.Next(1000, 9999)}";

    /// <summary>
    /// Remove a voz temporária ignorando qualquer erro: uma falha de limpeza nunca
    /// deve transformar uma execução bem-sucedida em falha.
    /// </summary>
    protected async Task TryDeleteAsync(HttpClient client, string url, HttpContent? body, CancellationToken cancellationToken)
    {
        if (!Benchmark.CleanupTemporaryVoices)
            return;

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Delete, url) { Content = body };
            using var response = await client.SendAsync(request, cancellationToken).ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
                Logger.LogDebug("{Provider}: limpeza da voz temporária retornou HTTP {Status}.", ProviderName, (int)response.StatusCode);
        }
        catch (Exception ex)
        {
            Logger.LogDebug("{Provider}: não foi possível remover a voz temporária — {Message}", ProviderName, ex.Message);
        }
    }

    // -----------------------------------------------------------------------------
    // Construção do resultado
    // -----------------------------------------------------------------------------

    private VoiceCloneResult BuildSuccess(
        CloneRequestContext context,
        ProviderAudio audio,
        int attempts,
        DateTimeOffset startedAt,
        long elapsedMs)
    {
        var duration = AudioInspector.TryGetDurationSeconds(audio.Bytes);
        var preparation = Math.Min(context.PreparationMilliseconds, elapsedMs);

        return new VoiceCloneResult
        {
            ProviderName = ProviderName,
            DisplayName = DisplayName,
            Kind = Kind,
            IsSuccess = true,
            Status = VoiceCloneStatus.Success,
            AudioBytes = audio.Bytes,
            AudioFormat = AudioFormats.Normalize(audio.Format, DefaultAudioFormat),
            AudioSizeBytes = audio.Bytes.LongLength,
            AudioDurationSeconds = duration,
            RealTimeFactor = duration is > 0 ? Math.Round(elapsedMs / (duration.Value * 1000.0), 3) : null,
            ElapsedMilliseconds = elapsedMs,
            PreparationMilliseconds = preparation,
            SynthesisMilliseconds = elapsedMs - preparation,
            HttpStatusCode = context.LastHttpStatusCode,
            Attempts = attempts,
            RunNumber = CurrentRunNumber,
            StartedAtUtc = startedAt,
            Metadata = new Dictionary<string, string>(context.Metadata, StringComparer.OrdinalIgnoreCase)
        };
    }

    private VoiceCloneResult BuildFailure(
        CloneRequestContext context,
        VoiceCloneStatus status,
        int attempts,
        DateTimeOffset startedAt,
        long elapsedMs,
        string message,
        string? responseBody)
    {
        var metadata = new Dictionary<string, string>(context.Metadata, StringComparer.OrdinalIgnoreCase);

        if (!string.IsNullOrWhiteSpace(responseBody))
            metadata["responseBody"] = HttpExtensions.Truncate(responseBody, 2000);

        return new VoiceCloneResult
        {
            ProviderName = ProviderName,
            DisplayName = DisplayName,
            Kind = Kind,
            IsSuccess = false,
            Status = status,
            AudioFormat = DefaultAudioFormat,
            ElapsedMilliseconds = elapsedMs,
            PreparationMilliseconds = Math.Min(context.PreparationMilliseconds, elapsedMs),
            SynthesisMilliseconds = 0,
            ErrorMessage = message,
            HttpStatusCode = context.LastHttpStatusCode,
            Attempts = attempts,
            RunNumber = CurrentRunNumber,
            StartedAtUtc = startedAt,
            Metadata = metadata
        };
    }

    private async Task DelayBeforeRetryAsync(int attempt, CancellationToken cancellationToken)
    {
        var baseDelay = Math.Max(0, Options.RetryDelayMilliseconds);
        if (baseDelay == 0)
            return;

        // Backoff exponencial com jitter, para não sincronizar retentativas de 12 provedores.
        var delay = baseDelay * Math.Pow(2, attempt - 1) + Random.Shared.Next(0, 250);

        try
        {
            await Task.Delay(TimeSpan.FromMilliseconds(Math.Min(delay, 15_000)), cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Cancelamento é tratado no laço principal.
        }
    }

    /// <summary>Retenta apenas erros transitórios — 4xx de configuração não melhoram com insistência.</summary>
    private static bool IsRetryable(HttpStatusCode? statusCode) => statusCode switch
    {
        null => true,
        HttpStatusCode.RequestTimeout => true,
        HttpStatusCode.TooManyRequests => true,
        HttpStatusCode.InternalServerError => true,
        HttpStatusCode.BadGateway => true,
        HttpStatusCode.ServiceUnavailable => true,
        HttpStatusCode.GatewayTimeout => true,
        _ => false
    };

    /// <summary>Transforma exceções de rede em mensagens úteis para quem esqueceu de subir o container.</summary>
    private static string? DescribeException(Exception? exception)
    {
        if (exception is null)
            return null;

        var inner = exception.InnerException;

        if (exception is HttpRequestException httpEx)
        {
            var socketError = (inner as System.Net.Sockets.SocketException)?.SocketErrorCode;

            return socketError switch
            {
                System.Net.Sockets.SocketError.ConnectionRefused =>
                    "Conexão recusada — o container/serviço não está ouvindo nessa porta.",
                System.Net.Sockets.SocketError.HostNotFound =>
                    "Host não encontrado — verifique a BaseUrl.",
                System.Net.Sockets.SocketError.TimedOut =>
                    "Timeout de conexão TCP — o serviço não respondeu.",
                _ => $"Falha de rede: {httpEx.Message}"
            };
        }

        return inner is null ? exception.Message : $"{exception.Message} ({inner.Message})";
    }
}
