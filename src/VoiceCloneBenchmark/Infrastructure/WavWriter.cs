using System.Buffers.Binary;
using System.Text;

namespace VoiceCloneBenchmark.Infrastructure;

/// <summary>
/// Encapsula PCM cru em um contêiner WAV/RIFF válido.
/// Necessário para servidores que devolvem PCM sem cabeçalho
/// (CosyVoice2 FastAPI, ElevenLabs com <c>output_format=pcm_*</c>, Resemble PCM_16).
/// </summary>
public static class WavWriter
{
    private const int HeaderSize = 44;

    /// <summary>Prefixa o buffer PCM com um cabeçalho RIFF/WAVE de 44 bytes.</summary>
    public static byte[] WrapPcm(ReadOnlySpan<byte> pcm, int sampleRate, int channels = 1, int bitsPerSample = 16)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sampleRate);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(channels);

        var blockAlign = channels * bitsPerSample / 8;
        var byteRate = sampleRate * blockAlign;
        var buffer = new byte[HeaderSize + pcm.Length];
        var span = buffer.AsSpan();

        // ---- RIFF ----
        WriteAscii(span, 0, "RIFF");
        BinaryPrimitives.WriteUInt32LittleEndian(span[4..], (uint)(36 + pcm.Length));
        WriteAscii(span, 8, "WAVE");

        // ---- fmt  ----
        WriteAscii(span, 12, "fmt ");
        BinaryPrimitives.WriteUInt32LittleEndian(span[16..], 16);                 // tamanho do bloco fmt (PCM)
        BinaryPrimitives.WriteUInt16LittleEndian(span[20..], 1);                  // 1 = PCM inteiro sem compressão
        BinaryPrimitives.WriteUInt16LittleEndian(span[22..], (ushort)channels);
        BinaryPrimitives.WriteUInt32LittleEndian(span[24..], (uint)sampleRate);
        BinaryPrimitives.WriteUInt32LittleEndian(span[28..], (uint)byteRate);
        BinaryPrimitives.WriteUInt16LittleEndian(span[32..], (ushort)blockAlign);
        BinaryPrimitives.WriteUInt16LittleEndian(span[34..], (ushort)bitsPerSample);

        // ---- data ----
        WriteAscii(span, 36, "data");
        BinaryPrimitives.WriteUInt32LittleEndian(span[40..], (uint)pcm.Length);

        pcm.CopyTo(span[HeaderSize..]);
        return buffer;
    }

    /// <summary>
    /// Devolve o buffer intacto se já for um WAV; caso contrário trata como PCM cru e encapsula.
    /// Evita gerar arquivos com cabeçalho duplicado quando o servidor muda de comportamento
    /// entre versões (o caso do FastAPI do CosyVoice).
    /// </summary>
    public static byte[] EnsureWav(byte[] data, int sampleRate, int channels = 1, int bitsPerSample = 16)
    {
        if (data.Length >= 12 &&
            data[0] == 'R' && data[1] == 'I' && data[2] == 'F' && data[3] == 'F' &&
            data[8] == 'W' && data[9] == 'A' && data[10] == 'V' && data[11] == 'E')
            return data;

        return WrapPcm(data, sampleRate, channels, bitsPerSample);
    }

    private static void WriteAscii(Span<byte> destination, int offset, string value)
        => Encoding.ASCII.GetBytes(value, destination[offset..]);
}
