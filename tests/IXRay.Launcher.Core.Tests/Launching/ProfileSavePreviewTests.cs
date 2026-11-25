using System.Buffers.Binary;
using IXRay.Launcher.Core.Launching;
using Xunit;

namespace IXRay.Launcher.Core.Tests.Launching;

public sealed class ProfileSavePreviewTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "ixray-save-preview-tests", Guid.NewGuid().ToString("N"));
    private readonly GameProfile profile = new() { Id = "cop", GameId = "cop" };
    private static readonly DateTime GameTime = new(2012, 8, 3, 9, 0, 59);

    [Theory]
    [InlineData("cop")]
    [InlineData("cs")]
    [InlineData("soc")]
    public void ReadsTheActualSidecarAndGameplayFields(string gameId)
    {
        var profile = new GameProfile { Id = gameId, GameId = gameId };
        var saves = new ProfileSaves(root);
        var folder = saves.GetDirectory(profile);
        Directory.CreateDirectory(folder);
        WriteSave(Path.Combine(folder, "save.1.scop"));
        WriteDds(Path.Combine(folder, "save.1.dds"));

        var preview = saves.ReadPreview(profile, Assert.Single(saves.List(profile)));

        Assert.Equal(GameTime, preview.GameTime);
        Assert.Equal(75, preview.HealthPercent);
        var screenshot = Assert.IsType<SaveScreenshot>(preview.Screenshot);
        Assert.Equal(2, screenshot.Width);
        Assert.Equal(1, screenshot.Height);
        Assert.Equal(new byte[] { 3, 2, 1, 255, 6, 5, 4, 255 }, screenshot.BgraPixels);
    }

    [Fact]
    public void ATruncatedScreenshotLeavesGameDataAvailable()
    {
        var saves = new ProfileSaves(root);
        var folder = saves.GetDirectory(profile);
        Directory.CreateDirectory(folder);
        WriteSave(Path.Combine(folder, "good.scop"));
        File.WriteAllBytes(Path.Combine(folder, "good.dds"), "DDS "u8.ToArray());

        var preview = saves.ReadPreview(profile, Assert.Single(saves.List(profile)));

        Assert.Null(preview.Screenshot);
        Assert.Equal(GameTime, preview.GameTime);
        Assert.Equal(75, preview.HealthPercent);
    }

    [Fact]
    public void UnrecognizedSaveDataLeavesTheScreenshotAvailable()
    {
        var saves = new ProfileSaves(root);
        var folder = saves.GetDirectory(profile);
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(Path.Combine(folder, "unknown.scop"), [1, 2, 3]);
        WriteDds(Path.Combine(folder, "unknown.dds"));

        var preview = saves.ReadPreview(profile, Assert.Single(saves.List(profile)));

        Assert.NotNull(preview.Screenshot);
        Assert.Null(preview.GameTime);
        Assert.Null(preview.HealthPercent);
    }

    private static void WriteSave(string path)
    {
        using var payload = new MemoryStream();
        using var data = new BinaryWriter(payload);
        data.Write(5u); // Game clock chunk
        data.Write(16u);
        data.Write(GameTime.Ticks / TimeSpan.TicksPerMillisecond);
        data.Write(10f);
        data.Write(10f);
        data.Write(2u); // Object registry chunk
        data.Write(22u);
        data.Write(1u);
        data.Write((ushort)8);
        data.Write(new byte[] { 1, 0, (byte)'a', (byte)'c', (byte)'t', (byte)'o', (byte)'r', 0 });
        data.Write((ushort)6);
        data.Write((ushort)0);
        data.Write(0.75f);

        using var file = new BinaryWriter(File.Create(path));
        file.Write(uint.MaxValue);
        file.Write(6u);
        file.Write((uint)payload.Length);
        file.Write((byte)(payload.Length + 17)); // LZO1X initial literal run
        file.Write(payload.ToArray());
        file.Write(new byte[] { 17, 0, 0 });
    }

    private static void WriteDds(string path)
    {
        var dds = new byte[136];
        "DDS "u8.CopyTo(dds);
        void Header(int offset, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(dds.AsSpan(offset), value);
        Header(4, 124);
        Header(8, 0x100F);
        Header(12, 1);
        Header(16, 2);
        Header(20, 8);
        Header(76, 32);
        Header(80, 0x41);
        Header(88, 32);
        Header(92, 0xff0000);
        Header(96, 0xff00);
        Header(100, 0xff);
        Header(104, 0xff000000);
        new byte[] { 3, 2, 1, 0, 6, 5, 4, 128 }.CopyTo(dds, 128);
        File.WriteAllBytes(path, dds);
    }

    public void Dispose()
    {
        if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
    }
}
