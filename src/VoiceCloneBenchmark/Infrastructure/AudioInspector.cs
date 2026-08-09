using System.Buffers.Binary;
using VoiceCloneBenchmark.Models;

namespace VoiceCloneBenchmark.Infrastructure;

/// <summary>
/// Inspeção de áudio sem dependências nativas: identifica o formato pelos magic bytes
/// e calcula a duração a partir do cabeçalho (WAV exato, MP3 estimado por CBR).
/// A duração alimenta o Real-Time Factor do relatório.
/// </summary>
public static class AudioInspector
{
    /// <summary>Detecta o formato real pelos bytes iniciais, ignorando o que o servidor declarou.</summary>
    public static string? DetectFormat(ReadOnlySpan<byte> data)
    {
        if (data.Length < 12)
            return null;

        // "RIFF"…"WAVE"
        if (data[0] == 'R' && data[1] == 'I' && data[2] == 'F' && data[3] == 'F' &&
            data[8] == 'W' && data[9] == 'A' && data[10] == 'V' && data[11] == 'E')
            return AudioFormats.Wav;

        // "ID3" ou frame sync MPEG (0xFF Ex/Fx)
        if (data[0] == 'I' && data[1] == 'D' && data[2] == '3')
            return AudioFormats.Mp3;
        if (data[0] == 0xFF && (data[1] & 0xE0) == 0xE0)
            return AudioFormats.Mp3;

        // "OggS"
        if (data[0] == 'O' && data[1] == 'g' && data[2] == 'g' && data[3] == 'S')
            return AudioFormats.Ogg;

        // "fLaC"
        if (data[0] == 'f' && data[1] == 'L' && data[2] == 'a' && data[3] == 'C')
            return AudioFormats.Flac;

        // "ftyp" no offset 4 → contêiner MP4/M4A
        if (data[4] == 'f' && data[5] == 't' && data[6] == 'y' && data[7] == 'p')
            return ".m4a";

        return null;
    }

    /// <summary>Duração em segundos, ou <c>null</c> quando o formato não permite inferir barato.</summary>
    public static double? TryGetDurationSeconds(ReadOnlySpan<byte> data)
    {
        var format = DetectFormat(data);

        return format switch
        {
            AudioFormats.Wav => TryGetWavDuration(data),
            AudioFormats.Mp3 => TryGetMp3DurationEstimate(data),
            _ => null
        };
    }

    /// <summary>
    /// Percorre os chunks RIFF procurando "fmt " (taxa de bytes) e "data" (tamanho).
    /// Duração = tamanho do bloco data / byte rate.
    /// </summary>
    public static double? TryGetWavDuration(ReadOnlySpan<byte> data)
    {
        if (data.Length < 44)
            return null;

        var position = 12; // pula "RIFF" + size + "WAVE"
        uint byteRate = 0;
        uint dataSize = 0;

        while (position + 8 <= data.Length)
        {
            var chunkId = data.Slice(position, 4);
            var chunkSize = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(position + 4, 4));
            var chunkBody = position + 8;

            if (chunkId[0] == 'f' && chunkId[1] == 'm' && chunkId[2] == 't' && chunkId[3] == ' ')
            {
                if (chunkBody + 16 > data.Length)
                    return null;

                byteRate = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(chunkBody + 8, 4));
            }
            else if (chunkId[0] == 'd' && chunkId[1] == 'a' && chunkId[2] == 't' && chunkId[3] == 'a')
            {
                // Alguns encoders de streaming gravam 0xFFFFFFFF quando o tamanho é desconhecido.
                dataSize = chunkSize is 0 or 0xFFFFFFFF
                    ? (uint)Math.Max(0, data.Length - chunkBody)
                    : Math.Min(chunkSize, (uint)Math.Max(0, data.Length - chunkBody));
                break;
            }

            // Chunks RIFF são alinhados em 2 bytes.
            position = chunkBody + (int)chunkSize + ((chunkSize % 2 == 0) ? 0 : 1);

            if (chunkSize == 0)
                break;
        }

        if (byteRate == 0 || dataSize == 0)
            return null;

        return Math.Round((double)dataSize / byteRate, 3);
    }

    /// <summary>
    /// Estimativa CBR: lê o primeiro frame MPEG válido e divide o tamanho do payload
    /// pelo bitrate. Arquivos VBR ficam imprecisos — suficiente para o RTF do relatório.
    /// </summary>
    public static double? TryGetMp3DurationEstimate(ReadOnlySpan<byte> data)
    {
        var offset = 0;

        // Pula a tag ID3v2 (header de 10 bytes + tamanho synchsafe de 28 bits).
        if (data.Length > 10 && data[0] == 'I' && data[1] == 'D' && data[2] == '3')
        {
            var tagSize = ((data[6] & 0x7F) << 21) | ((data[7] & 0x7F) << 14) | ((data[8] & 0x7F) << 7) | (data[9] & 0x7F);
            offset = 10 + tagSize;
        }

        for (var i = offset; i + 4 <= data.Length && i < offset + 8192; i++)
        {
            if (data[i] != 0xFF || (data[i + 1] & 0xE0) != 0xE0)
                continue;

            var versionBits = (data[i + 1] >> 3) & 0x03;   // 3 = MPEG1, 2 = MPEG2, 0 = MPEG2.5
            var layerBits = (data[i + 1] >> 1) & 0x03;     // 1 = Layer III
            var bitrateIndex = (data[i + 2] >> 4) & 0x0F;
            var sampleRateIndex = (data[i + 2] >> 2) & 0x03;

            if (layerBits != 1 || bitrateIndex is 0 or 0x0F || sampleRateIndex == 3 || versionBits == 1)
                continue;

            var isMpeg1 = versionBits == 3;
            var bitrate = (isMpeg1 ? Mpeg1Layer3Bitrates : Mpeg2Layer3Bitrates)[bitrateIndex];
            if (bitrate == 0)
                continue;

            var payloadBytes = data.Length - i;
            return Math.Round(payloadBytes * 8.0 / (bitrate * 1000.0), 3);
        }

        return null;
    }

    // kbps por índice — Layer III
    private static readonly int[] Mpeg1Layer3Bitrates = [0, 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320, 0];
    private static readonly int[] Mpeg2Layer3Bitrates = [0, 8, 16, 24, 32, 40, 48, 56, 64, 80, 96, 112, 128, 144, 160, 0];
}
