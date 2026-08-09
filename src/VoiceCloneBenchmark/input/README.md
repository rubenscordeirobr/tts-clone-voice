# Pasta de entrada

Coloque aqui os três arquivos que alimentam o benchmark.

| Arquivo | Obrigatório | Descrição |
|---|:---:|---|
| `reference.wav` | ✅ | Áudio de referência de **até 30 segundos** com a voz a ser clonada. `.mp3` também funciona — o nome pode ser ajustado em `Benchmark:ReferenceAudioFileName`. |
| `prompt_text.txt` | ✅ | Texto que todos os provedores vão sintetizar. Pode ser sobrescrito com `--text "..."`. |
| `reference_text.txt` | ⚠️ | Transcrição **literal** do que é falado em `reference.wav`. |

## Por que `reference_text.txt` importa

F5-TTS, CosyVoice 2 e GPT-SoVITS condicionam a geração no par *(áudio, transcrição)*.
Sem a transcrição eles caem para ASR automático (Whisper) — o que **adiciona latência**
à medição e piora a fidelidade do timbre. Os demais provedores ignoram o arquivo.

## Recomendações para a amostra de referência

- **10 a 20 segundos** é o ponto ideal: abaixo disso o timbre fica instável, acima o custo de clonagem sobe sem ganho proporcional.
- Fala contínua, sem música de fundo, sem ruído e sem outra pessoa falando junto.
- Mono, 16 kHz ou superior, WAV PCM 16-bit.
- Evite silêncios longos no começo e no fim.

## Se o arquivo não existir

O carregador procura `reference.wav`; não encontrando, usa o **primeiro** `.wav`/`.mp3`
em ordem alfabética nesta pasta e registra um aviso. Se não houver nenhum áudio,
o benchmark aborta indicando o caminho exato esperado.
