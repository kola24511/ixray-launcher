using System.Buffers.Binary;

namespace IXRay.Launcher.Core.Launching;

public sealed record SaveScreenshot(int Width, int Height, byte[] BgraPixels);

public sealed record ProfileSavePreview(SaveScreenshot? Screenshot, DateTime? GameTime, int? HealthPercent)
{
    internal static ProfileSavePreview Read(string savePath)
    {
        var gameplay = TryRead(savePath, ReadGameplay);
        var screenshot = TryRead(Path.ChangeExtension(savePath, ".dds"), ReadScreenshot);
        return new(screenshot, gameplay?.Time, gameplay?.Health);
    }

    private static T? TryRead<T>(string path, Func<Stream, T?> read) where T : class
    {
        try
        {
            if ((File.GetAttributes(path) & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0) return null;
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
                bufferSize: 32 * 1024, FileOptions.SequentialScan);
            return read(stream);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return null;
        }
    }

    private static Gameplay? ReadGameplay(Stream stream)
    {
        const uint AlifeVersion = 6;
        const uint GameTimeChunk = 5;
        const uint ObjectRegistryChunk = 2;
        const int MaxGameplayPrefix = 512 * 1024;

        Span<byte> header = stackalloc byte[12];
        stream.ReadExactly(header);
        if (BinaryPrimitives.ReadUInt32LittleEndian(header) != uint.MaxValue
            || BinaryPrimitives.ReadUInt32LittleEndian(header[4..]) != AlifeVersion)
            return null;

        var size = BinaryPrimitives.ReadUInt32LittleEndian(header[8..]);
        if (size == 0) return null;
        var buffer = new byte[(int)Math.Min(size, MaxGameplayPrefix)];
        var length = LzoSavePrefix.Decode(stream, buffer);
        var payload = buffer.AsSpan(0, length);
        return new(ReadGameTime(FindChunk(payload, GameTimeChunk)), ReadHealth(FindChunk(payload, ObjectRegistryChunk)));
    }

    private static ReadOnlySpan<byte> FindChunk(ReadOnlySpan<byte> data, uint id)
    {
        while (data.Length >= 8)
        {
            var type = BinaryPrimitives.ReadUInt32LittleEndian(data);
            var size = BinaryPrimitives.ReadUInt32LittleEndian(data[4..]);
            data = data[8..];
            if (type == id) return data[..(int)Math.Min(size, (uint)data.Length)];
            if (size > data.Length) break;
            data = data[(int)size..];
        }
        return [];
    }

    private static DateTime? ReadGameTime(ReadOnlySpan<byte> chunk)
    {
        if (chunk.Length < 16) return null;
        var milliseconds = BinaryPrimitives.ReadInt64LittleEndian(chunk);
        if (milliseconds <= 0 || milliseconds > DateTime.MaxValue.Ticks / TimeSpan.TicksPerMillisecond) return null;
        return new DateTime(milliseconds * TimeSpan.TicksPerMillisecond);
    }

    private static int? ReadHealth(ReadOnlySpan<byte> chunk)
    {
        // The registry writes the actor first: count, a sized M_SPAWN packet, then a sized M_UPDATE packet.
        if (chunk.Length < 14 || BinaryPrimitives.ReadUInt32LittleEndian(chunk) == 0) return null;
        var spawnSize = BinaryPrimitives.ReadUInt16LittleEndian(chunk[4..]);
        if (spawnSize < 8 || chunk.Length < 6 + spawnSize
            || BinaryPrimitives.ReadUInt16LittleEndian(chunk[6..]) != 1
            || !chunk.Slice(8, 6).SequenceEqual("actor\0"u8))
            return null;

        var update = chunk[(6 + spawnSize)..];
        if (update.Length < 8 || BinaryPrimitives.ReadUInt16LittleEndian(update) < 6
            || BinaryPrimitives.ReadUInt16LittleEndian(update[2..]) != 0)
            return null;

        var health = BinaryPrimitives.ReadSingleLittleEndian(update[4..]);
        return float.IsFinite(health) ? (int)MathF.Round(Math.Clamp(health, 0, 1) * 100) : null;
    }

    private static SaveScreenshot? ReadScreenshot(Stream stream)
    {
        // IX-Ray save thumbnails are uncompressed 32-bit DDS images.
        var header = new byte[128];
        stream.ReadExactly(header);
        uint Read(int offset) => BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(offset));

        if (!header.AsSpan(0, 4).SequenceEqual("DDS "u8) || Read(4) != 124 || Read(76) != 32
            || (Read(80) & 0x44) != 0x40 || Read(88) != 32 || Read(96) != 0x0000ff00)
            return null;

        var red = Read(92);
        var blue = Read(100);
        var rgba = red == 0x000000ff && blue == 0x00ff0000;
        if (!rgba && (red != 0x00ff0000 || blue != 0x000000ff)) return null;

        var width = Read(16);
        var height = Read(12);
        if (width is 0 or > 1024 || height is 0 or > 1024) return null;
        var rowBytes = (int)width * 4;
        var pitch = (Read(8) & 8) == 0 ? (uint)rowBytes : Read(20);
        if (pitch < rowBytes || pitch > 4096 || stream.Length - stream.Position < (long)pitch * height) return null;

        var pixels = new byte[rowBytes * (int)height];
        for (var row = 0; row < height; row++)
        {
            var line = pixels.AsSpan(row * rowBytes, rowBytes);
            stream.ReadExactly(line);
            stream.Position += pitch - rowBytes;
            for (var i = 0; i < line.Length; i += 4)
            {
                if (rgba) (line[i], line[i + 2]) = (line[i + 2], line[i]);
                line[i + 3] = 255;
            }
        }

        return new((int)width, (int)height, pixels);
    }

    private sealed record Gameplay(DateTime? Time, int? Health);
}
