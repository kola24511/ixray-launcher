using System.Buffers.Binary;
using IXRay.Launcher.Core.Localization;
using static IXRay.Launcher.Core.Localization.LocalizedText;

namespace IXRay.Launcher.Core.Launching;

// The engine uses raw LZO1X-1 blocks. See https://www.kernel.org/doc/html/latest/staging/lzo.html
internal static class LzoSavePrefix
{
    public static int Decode(Stream source, Span<byte> destination)
    {
        var written = 0;
        var state = 0;
        var token = ReadByte(source);
        if (token > 17)
        {
            var count = token - 17;
            state = Math.Min(count, 4);
            written = CopyLiterals(source, destination, count);
        }

        while (written < destination.Length)
        {
            if (written != 0) token = ReadByte(source);
            int count;
            int distance;
            int trailing;
            if (token >= 64)
            {
                count = (token >> 5) + 1;
                distance = 1 + ((token >> 2) & 7) + (ReadByte(source) << 3);
                trailing = token & 3;
            }
            else if (token >= 32)
            {
                count = 2 + ReadLength(source, token, 31);
                var operand = ReadOperand(source);
                distance = 1 + (operand >> 2);
                trailing = operand & 3;
            }
            else if (token >= 16)
            {
                count = 2 + ReadLength(source, token, 7);
                var operand = ReadOperand(source);
                var offset = ((token & 8) << 11) + (operand >> 2);
                if (offset == 0)
                {
                    if (count != 3 || operand != 0) throw L("InvalidEndOfLzo1xBlock").AsException(message => new InvalidDataException(message));
                    return written;
                }
                distance = 16384 + offset;
                trailing = operand & 3;
            }
            else if (state == 0)
            {
                var literals = 3 + ReadLength(source, token, 15);
                written += CopyLiterals(source, destination[written..], literals);
                state = 4;
                continue;
            }
            else
            {
                count = state == 4 ? 3 : 2;
                distance = (state == 4 ? 2049 : 1) + (token >> 2) + (ReadByte(source) << 2);
                trailing = token & 3;
            }

            if (distance > written) throw L("InvalidLzoBackReference").AsException(message => new InvalidDataException(message));
            var stop = written + Math.Min(count, destination.Length - written);
            while (written < stop)
            {
                destination[written] = destination[written - distance];
                written++;
            }

            written += CopyLiterals(source, destination[written..], trailing);
            state = trailing;
        }

        return written;
    }

    private static int ReadByte(Stream source)
    {
        var value = source.ReadByte();
        return value >= 0 ? value : throw new EndOfStreamException();
    }

    private static int ReadOperand(Stream source)
    {
        Span<byte> bytes = stackalloc byte[2];
        source.ReadExactly(bytes);
        return BinaryPrimitives.ReadUInt16LittleEndian(bytes);
    }

    private static int ReadLength(Stream source, int token, int mask)
    {
        var length = token & mask;
        if (length != 0) return length;

        length = mask;
        int next;
        while ((next = ReadByte(source)) == 0)
        {
            length += 255;
            if (length > 64 * 1024 * 1024) throw L("Lzo1xCommandIsTooLong").AsException(message => new InvalidDataException(message));
        }
        return length + next;
    }

    private static int CopyLiterals(Stream source, Span<byte> destination, int count)
    {
        var length = Math.Min(count, destination.Length);
        source.ReadExactly(destination[..length]);
        return length;
    }
}
