using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using IXRay.Launcher.Localization;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.VisualTree;
using IXRay.Launcher.Core;
using IXRay.Launcher.Core.Launching;
using IXRay.Launcher.Core.Localization;
using static IXRay.Launcher.Core.Localization.LocalizedText;

namespace IXRay.Launcher.Controls;

public partial class SavePreviewTip : UserControl
{
    private int loadVersion;

    public SavePreviewTip() => InitializeComponent();

    internal async Task LoadAsync(ProfileSaves saves, GameProfile profile, ProfileSaveFile save)
    {
        var version = ++loadVersion;
        ClearScreenshot();
        SaveName.Text = save.Name;
        SavedAt.Text = UiLanguage.Current.Render(L("Saved", save.ModifiedLocal));
        GameplayFields.IsVisible = false;
        PreviewStatus.Text = UiLanguage.Current.Render(L("ReadingSave"));
        PreviewStatus.IsVisible = true;

        ProfileSavePreview? preview;
        try { preview = await Task.Run(() => saves.ReadPreview(profile, save)); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
        {
            preview = null;
        }

        if (version != loadVersion) return;
        if (preview?.Screenshot is { } screenshot)
        {
            // IX-Ray resizes the whole frame to a square when saving its default thumbnail.
            Screenshot.Stretch = screenshot.Width == screenshot.Height ? Stretch.Fill : Stretch.Uniform;
            Screenshot.Source = CreateBitmap(screenshot);
            ScreenshotFrame.IsVisible = true;
        }

        var gameTime = preview?.GameTime;
        var health = preview?.HealthPercent;
        GameTimeLabel.IsVisible = GameTimeValue.IsVisible = gameTime.HasValue;
        GameTimeValue.Text = gameTime?.ToString("dd.MM.yyyy HH:mm");
        HealthLabel.IsVisible = HealthValue.IsVisible = health.HasValue;
        HealthValue.Text = $"{health}%";
        GameplayFields.IsVisible = gameTime.HasValue || health.HasValue;
        PreviewStatus.Text = UiLanguage.Current.Render(L("SaveDetailsAreUnavailable"));
        PreviewStatus.IsVisible = !ScreenshotFrame.IsVisible && !GameplayFields.IsVisible;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        loadVersion++;
        ClearScreenshot();
        base.OnDetachedFromVisualTree(e);
    }

    private void ClearScreenshot()
    {
        var previous = Screenshot.Source as Bitmap;
        Screenshot.Source = null;
        ScreenshotFrame.IsVisible = false;
        previous?.Dispose();
    }

    private static WriteableBitmap CreateBitmap(SaveScreenshot screenshot)
    {
        var bitmap = new WriteableBitmap(new PixelSize(screenshot.Width, screenshot.Height), new Vector(96, 96),
            PixelFormat.Bgra8888, AlphaFormat.Opaque);
        using var framebuffer = bitmap.Lock();
        var rowBytes = screenshot.Width * 4;
        if (framebuffer.RowBytes == rowBytes)
            Marshal.Copy(screenshot.BgraPixels, 0, framebuffer.Address, screenshot.BgraPixels.Length);
        else
            for (var row = 0; row < screenshot.Height; row++)
                Marshal.Copy(screenshot.BgraPixels, row * rowBytes, framebuffer.Address + row * framebuffer.RowBytes, rowBytes);

        return bitmap;
    }
}
