using System.Buffers.Binary;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using OmniXterm.Contracts.Terminal;

namespace OmniXterm.Terminal.Core.Scrollback;

internal static class ScrollbackBlockSerializer
{
    private const byte WrappedFlag = 1;

    public static byte[] CompressBlock(ReadOnlySpan<ScrollbackLine> lines)
    {
        using var output = new MemoryStream();
        try
        {
            using (var brotli = new BrotliStream(output, CompressionLevel.Fastest, leaveOpen: true))
            {
                Span<byte> header = stackalloc byte[4];
                BinaryPrimitives.WriteInt32LittleEndian(header, lines.Length);
                brotli.Write(header);

                Span<byte> lineHeader = stackalloc byte[5];
                for (int i = 0; i < lines.Length; i++)
                {
                    ScrollbackLine line = lines[i];
                    lineHeader[0] = line.IsWrapped ? WrappedFlag : (byte)0;
                    BinaryPrimitives.WriteInt32LittleEndian(lineHeader[1..], line.Cells.Length);
                    brotli.Write(lineHeader);

                    if (line.Cells.Length > 0)
                    {
                        ReadOnlySpan<byte> rawCells = MemoryMarshal.AsBytes(line.Cells.AsSpan());
                        brotli.Write(rawCells);
                    }
                }
            }

            return output.ToArray();
        }
        finally
        {
            if (output.TryGetBuffer(out ArraySegment<byte> buffer))
            {
                CryptographicOperations.ZeroMemory(buffer.AsSpan());
            }
        }
    }

    public static ScrollbackLine[] DecompressBlock(byte[] compressedData, int compressedLength)
    {
        using var input = new MemoryStream(compressedData, 0, compressedLength, writable: false);
        using var brotli = new BrotliStream(input, CompressionMode.Decompress);

        Span<byte> header = stackalloc byte[4];
        ReadExact(brotli, header);
        int lineCount = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (lineCount < 0)
        {
            throw new InvalidDataException($"Corrupted scrollback block line count: {lineCount}.");
        }

        var lines = new ScrollbackLine[lineCount];
        Span<byte> lineHeader = stackalloc byte[5];

        for (int i = 0; i < lineCount; i++)
        {
            ReadExact(brotli, lineHeader);
            bool isWrapped = (lineHeader[0] & WrappedFlag) != 0;
            int cellCount = BinaryPrimitives.ReadInt32LittleEndian(lineHeader[1..]);
            if (cellCount < 0)
            {
                throw new InvalidDataException($"Corrupted scrollback cell count: {cellCount}.");
            }

            if (cellCount == 0)
            {
                lines[i] = new ScrollbackLine([], isWrapped);
                continue;
            }

            var cells = new TerminalCell[cellCount];
            Span<byte> rawCells = MemoryMarshal.AsBytes(cells.AsSpan());
            ReadExact(brotli, rawCells);
            lines[i] = new ScrollbackLine(cells, isWrapped);
        }

        return lines;
    }

    private static void ReadExact(Stream stream, Span<byte> buffer)
    {
        int totalRead = 0;
        while (totalRead < buffer.Length)
        {
            int read = stream.Read(buffer[totalRead..]);
            if (read == 0)
            {
                throw new EndOfStreamException("Unexpected end of compressed scrollback block.");
            }

            totalRead += read;
        }
    }
}
