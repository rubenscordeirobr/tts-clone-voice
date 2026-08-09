# Voice Clone Benchmark — Relatório

- **ID:** `vcbench-20260809-020103`
- **Início (UTC):** 2026-08-09 02:01:03
- **Duração total da rodada:** 4.139 ms
- **Máquina:** RUBENS-PC — Microsoft Windows 10.0.26200 (16 vCPU)
- **Runtime:** .NET 10.0.10

## Entrada

- **Referência:** `reference.wav` (375 KB, 12.0s)
- **Texto:** 216 caracteres / 37 palavras
- **Execuções por provedor:** 1

> A clonagem de voz zero-shot permite reproduzir o timbre de uma pessoa a partir de poucos segundos de áudio. Este texto é usado para comparar, em condições idênticas, a latência e a qualidade de cada provedor testado.

## Resultados

| # | Provedor | Tipo | Status | Média (ms) | Min | Max | p95 | Prep | Síntese | RTF | Formato | Sucesso |
|---|----------|------|--------|-----------:|----:|----:|----:|-----:|--------:|----:|---------|--------:|
| – | Chatterbox TTS (Docker) | Docker | ❌ Falha | – | – | – | – | – | – | – | – | 0/1 |
| – | F5-TTS (Docker / LocalAI) | Docker | ❌ Falha | – | – | – | – | – | – | – | – | 0/1 |
| – | XTTS v2 (Coqui, Docker) | Docker | ❌ Falha | – | – | – | – | – | – | – | – | 0/1 |
| – | OpenVoice v2 / MeloTTS (Docker) | Docker | ❌ Falha | – | – | – | – | – | – | – | – | 0/1 |
| – | CosyVoice 2 (Docker) | Docker | ❌ Falha | – | – | – | – | – | – | – | – | 0/1 |
| – | GPT-SoVITS (Docker) | Docker | ⚪ Desabilitado | – | – | – | – | – | – | – | – | 0/1 |
| – | ElevenLabs (Instant Voice Cloning) | Cloud | ⏭ Pulado | – | – | – | – | – | – | – | – | 0/1 |
| – | Cartesia Sonic | Cloud | ⏭ Pulado | – | – | – | – | – | – | – | – | 0/1 |
| – | Play.ht (Instant Clone) | Cloud | ⏭ Pulado | – | – | – | – | – | – | – | – | 0/1 |
| – | Resemble AI | Cloud | ⏭ Pulado | – | – | – | – | – | – | – | – | 0/1 |
| – | Speechify (Simba) | Cloud | ⏭ Pulado | – | – | – | – | – | – | – | – | 0/1 |
| – | Fish Audio (OpenAudio S1) | Cloud | ⏭ Pulado | – | – | – | – | – | – | – | – | 0/1 |

**Taxa de sucesso global:** 0% (0/5 execuções) · 7 provedor(es) pulado(s).

## Falhas e provedores pulados

- **Chatterbox TTS (Docker)** (`Failed`): Conexão recusada — o container/serviço não está ouvindo nessa porta.
- **F5-TTS (Docker / LocalAI)** (`Failed`): Conexão recusada — o container/serviço não está ouvindo nessa porta.
- **XTTS v2 (Coqui, Docker)** (`Failed`): Conexão recusada — o container/serviço não está ouvindo nessa porta.
- **OpenVoice v2 / MeloTTS (Docker)** (`Failed`): Conexão recusada — o container/serviço não está ouvindo nessa porta.
- **CosyVoice 2 (Docker)** (`Failed`): Conexão recusada — o container/serviço não está ouvindo nessa porta.
- **GPT-SoVITS (Docker)** (`Disabled`): Desabilitado em appsettings.json ("Enabled": false).
- **ElevenLabs (Instant Voice Cloning)** (`Skipped`): API key não configurada (defina "Providers:ElevenLabs:ApiKey" no appsettings.Local.json, user-secrets ou variável de ambiente).
- **Cartesia Sonic** (`Skipped`): API key não configurada (defina "Providers:Cartesia:ApiKey" no appsettings.Local.json, user-secrets ou variável de ambiente).
- **Play.ht (Instant Clone)** (`Skipped`): API key não configurada (defina "Providers:PlayHT:ApiKey" no appsettings.Local.json, user-secrets ou variável de ambiente).
- **Resemble AI** (`Skipped`): API key não configurada (defina "Providers:Resemble:ApiKey" no appsettings.Local.json, user-secrets ou variável de ambiente).
- **Speechify (Simba)** (`Skipped`): API key não configurada (defina "Providers:Speechify:ApiKey" no appsettings.Local.json, user-secrets ou variável de ambiente).
- **Fish Audio (OpenAudio S1)** (`Skipped`): API key não configurada (defina "Providers:FishAudio:ApiKey" no appsettings.Local.json, user-secrets ou variável de ambiente).

---

_Gerado por VoiceCloneBenchmark (.NET 10)._
