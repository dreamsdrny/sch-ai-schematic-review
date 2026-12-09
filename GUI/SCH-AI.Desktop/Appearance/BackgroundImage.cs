using System.IO;
using System.Windows.Media.Imaging;
using SchAi.Data.Settings;

namespace SchAi.Desktop.Appearance;

public static class BackgroundImage
{
    public const long FileLimit = 20 * 1024 * 1024;
    public const long PixelLimit = 20_000_000;
    public static BitmapSource Load(string path)
    {
        if (new FileInfo(path).Length > FileLimit) throw new InvalidDataException(UiText.Choose("背景图片超过 20MB，请先缩小。", "Image exceeds 20 MB. Resize it first."));
        if (Path.GetExtension(path).ToLowerInvariant() is not (".png" or ".jpg" or ".jpeg" or ".bmp"))
            throw new InvalidDataException(UiText.Choose("仅支持 PNG、JPEG、BMP 本地图片。", "Only local PNG, JPEG and BMP images are supported."));
        using var stream = File.OpenRead(path);
        var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
        if (decoder.Frames.Count != 1) throw new InvalidDataException(UiText.Choose("不支持动画或多帧背景。", "Animated / multi-frame backgrounds are not supported."));
        var frame = decoder.Frames[0];
        if ((long)frame.PixelWidth * frame.PixelHeight > PixelLimit || frame.PixelWidth > 10000 || frame.PixelHeight > 10000)
            throw new InvalidDataException(UiText.Choose("图片尺寸过大，请缩小到 2000 万像素以内。", "Image is too large. Resize below 20 million pixels."));
        var bitmap = new BitmapImage();
        stream.Position = 0;
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.StreamSource = stream;
        if (frame.PixelWidth > 2560) bitmap.DecodePixelWidth = 2560;
        bitmap.EndInit();
        bitmap.Freeze();
        return bitmap;
    }

    public static string Import(string path, DesktopPreferencesStore store)
    {
        var bitmap = Load(path);
        Directory.CreateDirectory(store.BackgroundRoot);
        var name = Guid.NewGuid().ToString("N") + ".png";
        var target = store.BackgroundPath(name);
        try
        {
            using var stream = File.Create(target);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            encoder.Save(stream);
        }
        catch { if (File.Exists(target)) File.Delete(target); throw; }
        return name;
    }
}
