# VoiceCloneBenchmark

Benchmark de **clonagem de voz zero-shot** em .NET 10. Dispara a mesma tarefa —
o mesmo áudio de referência e o mesmo texto — **simultaneamente** contra 12 provedores
(containers Docker locais e APIs pagas), salva os áudios gerados e mede latência,
taxa de sucesso e Real-Time Factor.

```bash
docker compose up -d && dotnet run --project src/VoiceCloneBenchmark
```

---

## Índice

- [O que ele faz](#o-que-ele-faz)
- [Provedores suportados](#provedores-suportados)
- [Começando](#começando)
- [Configuração e credenciais](#configuração-e-credenciais)
- [Linha de comando](#linha-de-comando)
- [Saída gerada](#saída-gerada)
- [Métricas: como ler](#métricas-como-ler)
- [Arquitetura](#arquitetura)
- [Adicionando um novo provedor](#adicionando-um-novo-provedor)
- [Solução de problemas](#solução-de-problemas)

---

## O que ele faz

1. Lê `input/reference.wav` (até 30 s) e `input/prompt_text.txt`.
2. Dispara **todos os provedores habilitados em paralelo**, num único `Task.WhenAll`.
3. Isola falhas: provedor que quebra vira uma linha vermelha no relatório e **não afeta os demais**.
4. Pula automaticamente as APIs pagas sem chave configurada — `Skipped`, nunca `Failed`.
5. Salva cada áudio em `output/<timestamp>/{Provedor}_output.{ext}`.
6. Gera `summary_report.json` + `summary_report.md` e um dashboard no console.

---

## Provedores suportados

### Containers auto-hospedados (Docker)

| Chave | Projeto | Porta | Como envia a referência |
|---|---|---:|---|
| `Chatterbox` | Chatterbox TTS (Resemble AI) | 4123 | multipart na própria requisição |
| `F5TTS` | F5-TTS (LocalAI / REST / Gradio) | 8080 | voz pré-registrada · multipart · Gradio |
| `XTTS` | XTTS v2 (Coqui) | 8020 | `/clone_speaker` → `/tts` (duas etapas) |
| `OpenVoice` | OpenVoice v2 / MeloTTS | 8081 | multipart (campos configuráveis) |
| `CosyVoice2` | CosyVoice 2 (Alibaba) | 50000 | multipart + `prompt_text` |
| `GptSoVits` | GPT-SoVITS | 9880 | caminho de arquivo no container |

### APIs pagas

| Chave | Serviço | Fluxo | Credenciais |
|---|---|---|---|
| `ElevenLabs` | ElevenLabs IVC | `/v1/voices/add` → TTS → delete | `xi-api-key` |
| `Cartesia` | Cartesia Sonic | `/voices/clone` → `/tts/bytes` → delete | `X-API-Key` + `Cartesia-Version` |
| `PlayHT` | Play.ht Instant Clone | `/cloned-voices/instant` → `/tts/stream` → delete | Bearer **+ `X-USER-ID`** |
| `Resemble` | Resemble AI | voz do painel → `/stream` (ou clips) | Bearer + Project/Voice UUID |
| `Speechify` | Speechify Simba | `/v1/voices` → `/v1/audio/speech` → delete | Bearer + consentimento |
| `FishAudio` | Fish Audio OpenAudio S1 | `/model` → `/v1/tts` → delete | Bearer |

> **Resemble é diferente dos outros.** A API não tem um endpoint que aceite o WAV e
> devolva o áudio clonado na mesma chamada — a voz é um recurso persistente.
> Crie o projeto e a voz uma vez no painel e informe `ProjectUuid` + `VoiceUuid`.
> Detalhes completos em [`ResembleProvider.cs`](src/VoiceCloneBenchmark/Providers/Cloud/ResembleProvider.cs).

---

## Começando

### 1. Prepare a entrada

```
src/VoiceCloneBenchmark/input/
├── reference.wav        ← 10–20 s da voz a clonar (obrigatório)
├── prompt_text.txt      ← texto a sintetizar (já vem preenchido)
└── reference_text.txt   ← transcrição literal do reference.wav (recomendado)
```

`reference_text.txt` é usado por F5-TTS, CosyVoice 2 e GPT-SoVITS. Sem ele, esses
modelos caem para transcrição automática — o que **adiciona latência à medição** e
piora a fidelidade. Os demais provedores ignoram o arquivo.

### 2. Suba os containers (opcional)

```bash
docker compose up -d
```

Sem Docker, o benchmark roda só com as APIs pagas — os containers aparecem como falha
de conexão, o que é informação legítima do relatório.

### 3. Rode

```bash
dotnet run --project src/VoiceCloneBenchmark
```

Antes disso, vale conferir o que está pronto para rodar:

```bash
dotnet run --project src/VoiceCloneBenchmark -- --list
```

> A solução usa `VoiceCloneBenchmark.slnx`, o formato do SDK .NET 10 — suportado por
> `dotnet`, Rider e Visual Studio 17.13+. Em versões mais antigas do Visual Studio,
> gere o formato clássico com `dotnet sln migrate` ou abra o `.csproj` direto.

---

## Configuração e credenciais

Todo o comportamento está em [`appsettings.json`](src/VoiceCloneBenchmark/appsettings.json),
que aceita comentários. Cada provedor tem `"Enabled": true/false` e a sua `BaseUrl`.

**Nunca coloque chaves no `appsettings.json`** — ele é versionado. Use uma destas três
opções, em ordem crescente de precedência:

```bash
# 1. arquivo local (ignorado pelo Git)
cp src/VoiceCloneBenchmark/appsettings.Local.example.json \
   src/VoiceCloneBenchmark/appsettings.Local.json

# 2. user-secrets
dotnet user-secrets --project src/VoiceCloneBenchmark set "Providers:ElevenLabs:ApiKey" "sk-..."

# 3. variável de ambiente (prefixo VCB_, duplo underscore como separador)
setx VCB_Providers__ElevenLabs__ApiKey "sk-..."
```

Provedor cloud sem chave é **pulado**, com o motivo exato impresso no relatório.

### Ajustes sem recompilar

Cada provedor tem um bloco `Extra` que é mesclado no corpo/formulário da requisição.
Quando um fork do container adiciona um parâmetro novo, declare-o ali:

```jsonc
"Chatterbox": {
  "Extra": { "seed": "42", "min_p": "0.05" }
}
```

Os nomes de campo do multipart (`AudioFieldName`, `TextFieldName`) e os caminhos de
endpoint também são configuráveis — os wrappers REST da comunidade divergem bastante
entre si.

---

## Linha de comando

```bash
dotnet run --project src/VoiceCloneBenchmark -- [opções]
```

| Opção | Efeito |
|---|---|
| `-t, --text "..."` | Texto a sintetizar (sobrescreve o arquivo) |
| `-r, --reference <arq>` | Áudio de referência |
| `-n, --runs <n>` | Execuções por provedor (habilita mediana/p95/desvio) |
| `--only a,b,c` / `--skip a,b` | Filtra provedores |
| `--language pt` | Idioma |
| `--timeout <s>` / `--global-timeout <s>` | Timeout por provedor / da rodada |
| `--parallelism <n>` | Limita simultâneos (`0` = todos) |
| `--warmup` | Rodada de aquecimento descartada |
| `--no-cleanup` | Preserva as vozes temporárias nas APIs pagas |
| `-l, --list` | Lista provedores e estado da configuração |

```bash
# comparar só os dois mais rápidos, 5 vezes cada, com aquecimento
dotnet run --project src/VoiceCloneBenchmark -- --only Cartesia,ElevenLabs --runs 5 --warmup
```

**Códigos de saída:** `0` tudo certo · `1` houve falhas · `2` erro fatal — prontos para CI.

---

## Saída gerada

```
output/2026-08-08_23-05-47/
├── Chatterbox_output.wav
├── ElevenLabs_output.mp3
├── XTTS_output.wav
├── XTTS_run2_output.wav          ← quando --runs > 1
├── summary_report.json           ← completo, machine-readable
├── summary_report.md             ← tabela para PR/wiki
└── _errors/
    └── XTTS_error.txt            ← corpo bruto da resposta que falhou
```

O `_errors/` é o que mais economiza tempo na prática: quando um container devolve
HTML de erro com status 200, o corpo inteiro fica salvo ali.

---

## Métricas: como ler

| Métrica | Significado |
|---|---|
| **Tempo (ms)** | Latência ponta a ponta: preparação + síntese + download |
| **prep** | Criação da voz / upload da referência. Alto = custo de clonagem |
| **síntese** | Só a chamada de TTS. É o número que se repete em produção |
| **RTF** | `latência ÷ duração do áudio`. `0.05×` = gerou 20× mais rápido que o tempo real |
| **p95 / desvio** | Só com `--runs > 1`. Desvio alto = provedor instável |
| **Duração da rodada** | Como tudo roda em paralelo, equivale ao provedor mais lento |

A separação **prep × síntese** é o dado mais útil do relatório. XTTS, por exemplo,
gasta a maior parte do tempo em `/clone_speaker` — em produção esses latentes são
calculados uma vez e reaproveitados, então a latência real por frase é a coluna
`síntese`, não o total.

---

## Arquitetura

```
Program.cs                     Host + DI + CLI
 └─ BenchmarkRunner            Task.WhenAll sobre IEnumerable<IVoiceCloneProvider>
     ├─ BenchmarkInputLoader   lê o WAV UMA vez e compartilha entre todos
     ├─ VoiceCloneProviderBase timing · timeout · retry · exceção → resultado
     │   ├─ Providers/SelfHosted/*   6 containers
     │   └─ Providers/Cloud/*        6 APIs pagas
     ├─ BenchmarkReportWriter  summary_report.json + .md
     └─ ConsoleDashboard       Spectre.Console (degrada em terminal não interativo)
```

Decisões que valem menção:

- **`IHttpClientFactory` com client nomeado por provedor.** Cada um tem sua
  autenticação e seu pool. `HttpClient.Timeout` fica infinito de propósito: o
  cancelamento é feito por `CancellationTokenSource` na classe base, o que dá controle
  exato do timeout por provedor e mantém a latência medida fiel.
- **Nenhuma task lança.** A classe base converte toda exceção em `VoiceCloneResult`.
  É isso que garante que um container fora do ar não derrube o `Task.WhenAll`.
- **Repetições são sequenciais dentro do provedor.** Rodar as N repetições em paralelo
  mediria concorrência, não latência.
- **O formato do áudio vem dos magic bytes**, não do `Content-Type` — vários
  servidores mentem no header.
- **PCM cru é encapsulado em WAV** (CosyVoice 2, Resemble PCM_16) antes de salvar.

---

## Adicionando um novo provedor

Três passos, sem tocar em nada existente:

```csharp
// 1. Options
public sealed class MeuTtsOptions : ProviderOptions
{
    public string SynthesizePath { get; set; } = "/api/tts";
}

// 2. Provider
public sealed class MeuTtsProvider(...) : VoiceCloneProviderBase<MeuTtsOptions>(...)
{
    public const string Key = "MeuTTS";
    public override string ProviderName => Key;
    public override ProviderKind Kind => ProviderKind.SelfHosted;

    protected override async Task<ProviderAudio> ExecuteAsync(
        CloneRequestContext context, CancellationToken cancellationToken)
    {
        using var form = new MultipartFormDataContent();
        form.AddTextField("text", context.Text);
        form.AddReferenceAudio(context, "speaker_wav");

        using var response = await CreateClient()
            .PostAsync(BuildUrl(Options.SynthesizePath), form, cancellationToken);

        return await response.ReadAudioAsync(
            ProviderName, "Síntese MeuTTS", DefaultAudioFormat, cancellationToken);
    }
}
```

```csharp
// 3. Registro — ServiceCollectionExtensions.cs
services.AddProvider<MeuTtsProvider, MeuTtsOptions>(configuration, MeuTtsProvider.Key);
```

Acrescente a seção `Providers:MeuTTS` no `appsettings.json` e pronto: timing, timeout,
retentativa, tratamento de erro, salvamento do arquivo e relatório já vêm de graça.

---

## Solução de problemas

| Sintoma | Causa provável |
|---|---|
| `Conexão recusada` | Container não está no ar ou a porta divergiu da `BaseUrl` |
| `API key não configurada` | Provedor cloud pulado — preencha `appsettings.Local.json` |
| Retornou `text/html` em vez de áudio | Endpoint errado; veja o corpo em `_errors/` |
| ElevenLabs HTTP 401 | A chave vai no header `xi-api-key`, não em `Authorization` |
| Play.ht HTTP 403 | Faltou o `UserId` (header `X-USER-ID`) |
| Cartesia HTTP 400 | `Cartesia-Version` desatualizado, ou `Encoding`/`container` incompatíveis |
| GPT-SoVITS não acha o arquivo | `ReferenceAudioServerPath` precisa ser o caminho **dentro** do container |
| Primeira rodada muito lenta | Carga do modelo na GPU — use `--warmup` |
| Tabela do console cortada | Aumente o terminal; o relatório completo está no `.md` |

---

## Aviso legal

Clonar a voz de alguém exige **consentimento explícito** do titular. Speechify e
ElevenLabs pedem essa declaração na própria API; a obrigação legal existe
independentemente do provedor. Use amostras suas ou com autorização documentada.

---

## Licença

MIT.
