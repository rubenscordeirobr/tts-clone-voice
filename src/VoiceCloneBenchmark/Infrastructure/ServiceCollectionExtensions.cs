using System.Net;
using System.Net.Http.Headers;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using VoiceCloneBenchmark.Abstractions;
using VoiceCloneBenchmark.Benchmarking;
using VoiceCloneBenchmark.Configuration;
using VoiceCloneBenchmark.Configuration.Providers;
using VoiceCloneBenchmark.Providers.Cloud;
using VoiceCloneBenchmark.Providers.SelfHosted;

namespace VoiceCloneBenchmark.Infrastructure;

/// <summary>
/// Composição do container de DI. Todo provedor entra como <see cref="IVoiceCloneProvider"/>,
/// de modo que o <see cref="BenchmarkRunner"/> recebe simplesmente
/// <c>IEnumerable&lt;IVoiceCloneProvider&gt;</c> e não conhece nenhuma implementação concreta —
/// adicionar um 13º provedor é uma linha aqui e uma seção no appsettings.json.
/// </summary>
public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddVoiceCloneBenchmark(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<BenchmarkOptions>()
                .Bind(configuration.GetSection(BenchmarkOptions.SectionName))
                .ValidateOnStart();

        // ---------------------------------------------------------------------
        // Containers auto-hospedados (Docker) — não exigem API key
        // ---------------------------------------------------------------------
        services.AddProvider<ChatterboxProvider, ChatterboxOptions>(configuration, ChatterboxProvider.Key);
        services.AddProvider<F5TtsProvider, F5TtsOptions>(configuration, F5TtsProvider.Key);
        services.AddProvider<XttsProvider, XttsOptions>(configuration, XttsProvider.Key);
        services.AddProvider<OpenVoiceProvider, OpenVoiceOptions>(configuration, OpenVoiceProvider.Key);
        services.AddProvider<CosyVoiceProvider, CosyVoiceOptions>(configuration, CosyVoiceProvider.Key);
        services.AddProvider<GptSoVitsProvider, GptSoVitsOptions>(configuration, GptSoVitsProvider.Key);

        // ---------------------------------------------------------------------
        // APIs pagas — cada uma tem seu próprio esquema de autenticação
        // ---------------------------------------------------------------------

        // ElevenLabs: header proprietário `xi-api-key` (não é Bearer).
        services.AddProvider<ElevenLabsProvider, ElevenLabsOptions>(configuration, ElevenLabsProvider.Key,
            (client, opt) => client.DefaultRequestHeaders.TryAddWithoutValidation("xi-api-key", opt.ApiKey));

        // Cartesia: X-API-Key + Cartesia-Version (ambos obrigatórios).
        services.AddProvider<CartesiaProvider, CartesiaOptions>(configuration, CartesiaProvider.Key,
            (client, opt) =>
            {
                client.DefaultRequestHeaders.TryAddWithoutValidation("X-API-Key", opt.ApiKey);
                client.DefaultRequestHeaders.TryAddWithoutValidation("Cartesia-Version", opt.ApiVersion);
            });

        // Play.ht: Bearer + X-USER-ID.
        services.AddProvider<PlayHtProvider, PlayHtOptions>(configuration, PlayHtProvider.Key,
            (client, opt) =>
            {
                client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", opt.ApiKey);
                client.DefaultRequestHeaders.TryAddWithoutValidation("X-USER-ID", opt.UserId);
            });

        // Resemble: Bearer. Precisa de DOIS clients — a API REST e o cluster de streaming
        // ficam em hosts diferentes, e cada host merece seu próprio pool de conexões.
        services.AddProvider<ResembleProvider, ResembleOptions>(configuration, ResembleProvider.Key,
            (client, opt) => client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", opt.ApiKey));

        services.AddNamedHttpClient<ResembleOptions>(ResembleProvider.StreamClientKey, ResembleProvider.Key,
            (client, opt) => client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", opt.ApiKey));

        // Speechify: Bearer.
        services.AddProvider<SpeechifyProvider, SpeechifyOptions>(configuration, SpeechifyProvider.Key,
            (client, opt) => client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", opt.ApiKey));

        // Fish Audio: Bearer (o motor vai no header `model`, por requisição).
        services.AddProvider<FishAudioProvider, FishAudioOptions>(configuration, FishAudioProvider.Key,
            (client, opt) => client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", opt.ApiKey));

        // ---------------------------------------------------------------------
        // Serviços do benchmark
        // ---------------------------------------------------------------------
        services.AddSingleton<BenchmarkInputLoader>();
        services.AddSingleton<BenchmarkReportWriter>();
        services.AddSingleton<ConsoleDashboard>();
        services.AddSingleton<BenchmarkRunner>();

        return services;
    }

    /// <summary>
    /// Registra um provedor completo: opções nomeadas + HttpClient nomeado + o próprio provedor.
    /// </summary>
    /// <param name="configureClient">
    /// Aplica a autenticação específica do provedor no <c>HttpClient</c>. Executado uma vez
    /// por instância do client criada pela factory.
    /// </param>
    private static IServiceCollection AddProvider<TProvider, TOptions>(
        this IServiceCollection services,
        IConfiguration configuration,
        string providerKey,
        Action<HttpClient, TOptions>? configureClient = null)
        where TProvider : class, IVoiceCloneProvider
        where TOptions : ProviderOptions
    {
        // Opções NOMEADAS: a base lê via IOptionsMonitor<TOptions>.Get(ProviderName).
        services.AddOptions<TOptions>(providerKey)
                .Bind(configuration.GetSection($"Providers:{providerKey}"));

        services.AddNamedHttpClient(providerKey, providerKey, configureClient);

        services.AddSingleton<IVoiceCloneProvider, TProvider>();

        return services;
    }

    /// <summary>
    /// Cria um <c>HttpClient</c> nomeado com pool de conexões saudável.
    ///
    /// Pontos deliberados:
    ///  • <c>Timeout = InfiniteTimeSpan</c> — o cancelamento é feito pelo
    ///    <c>CancellationTokenSource</c> da classe base, o que dá controle exato sobre
    ///    o timeout POR PROVEDOR e mantém a medição de latência fiel.
    ///  • <c>PooledConnectionLifetime</c> — recicla conexões para respeitar mudanças de DNS
    ///    sem cair no problema clássico de socket exhaustion do <c>new HttpClient()</c>.
    ///  • <c>MaxConnectionsPerServer</c> generoso: 12 provedores disparam ao mesmo tempo e
    ///    alguns fazem 2–3 chamadas encadeadas.
    /// </summary>
    private static IServiceCollection AddNamedHttpClient<TOptions>(
        this IServiceCollection services,
        string clientName,
        string optionsName,
        Action<HttpClient, TOptions>? configureClient)
        where TOptions : ProviderOptions
    {
        services.AddHttpClient(clientName)
                .ConfigureHttpClient((serviceProvider, client) =>
                {
                    var options = serviceProvider
                        .GetRequiredService<Microsoft.Extensions.Options.IOptionsMonitor<TOptions>>()
                        .Get(optionsName);

                    client.Timeout = Timeout.InfiniteTimeSpan;
                    client.DefaultRequestVersion = HttpVersion.Version11;
                    client.DefaultRequestHeaders.UserAgent.ParseAdd("VoiceCloneBenchmark/1.0 (+dotnet-10)");
                    client.DefaultRequestHeaders.ExpectContinue = false;

                    configureClient?.Invoke(client, options);

                    // Headers arbitrários do appsettings (útil para proxies e gateways corporativos).
                    foreach (var (key, value) in options.Headers)
                    {
                        if (!string.IsNullOrWhiteSpace(value))
                            client.DefaultRequestHeaders.TryAddWithoutValidation(key, value);
                    }
                })
                .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
                {
                    PooledConnectionLifetime = TimeSpan.FromMinutes(5),
                    PooledConnectionIdleTimeout = TimeSpan.FromMinutes(2),
                    MaxConnectionsPerServer = 32,
                    AutomaticDecompression = DecompressionMethods.All,
                    EnableMultipleHttp2Connections = true,
                    ConnectTimeout = TimeSpan.FromSeconds(20)
                });

        return services;
    }
}
