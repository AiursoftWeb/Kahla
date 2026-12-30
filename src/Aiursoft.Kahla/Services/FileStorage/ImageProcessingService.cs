using Aiursoft.Scanner.Abstractions;
using Microsoft.Extensions.Caching.Memory;
using SkiaSharp;

namespace Aiursoft.Kahla.Services.FileStorage;

public class ImageProcessingService(
    FeatureFoldersProvider folders,
    StorageService storageService,
    IMemoryCache memoryCache,
    ILogger<ImageProcessingService> logger,
    FileLockProvider fileLockProvider) : ITransientDependency
{
    private const long MaxDecodedImagePixels = 50_000_000;
    private static readonly SemaphoreSlim GlobalProcessingGate = new(
        Math.Clamp(Environment.ProcessorCount, 2, 4),
        Math.Clamp(Environment.ProcessorCount, 2, 4));

    public Task<bool> IsValidImageAsync(IFormFile file)
    {
        try
        {
            using var stream = file.OpenReadStream();
            using var codec = SKCodec.Create(stream);
            return Task.FromResult(codec is not null &&
                                   codec.Info.Width > 0 &&
                                   codec.Info.Height > 0 &&
                                   (long)codec.Info.Width * codec.Info.Height <= MaxDecodedImagePixels);
        }
        catch (Exception e)
        {
            logger.LogWarning(e, "Uploaded file {FileName} is not a valid raster image", file.FileName);
            return Task.FromResult(false);
        }
    }

    public Task<bool> IsValidImageAsync(string imagePath)
    {
        FileInfo fileInfo;
        try
        {
            fileInfo = new FileInfo(imagePath);
            if (!fileInfo.Exists || fileInfo.Length <= 0)
            {
                logger.LogWarning("File with path {ImagePath} is not a valid image", imagePath);
                return Task.FromResult(false);
            }
        }
        catch (Exception e)
        {
            logger.LogWarning(e, "File with path {ImagePath} is not a valid image", imagePath);
            return Task.FromResult(false);
        }

        var cacheKey = $"img-valid:{Path.GetFullPath(imagePath)}:{fileInfo.LastWriteTimeUtc.Ticks}:{fileInfo.Length}";
        if (memoryCache.TryGetValue(cacheKey, out bool cachedIsValid))
        {
            return Task.FromResult(cachedIsValid);
        }

        bool isValid;
        try
        {
            using var codec = SKCodec.Create(imagePath);
            isValid = codec is not null &&
                      codec.Info.Width > 0 &&
                      codec.Info.Height > 0 &&
                      (long)codec.Info.Width * codec.Info.Height <= MaxDecodedImagePixels;
        }
        catch (Exception e)
        {
            logger.LogWarning(e, "File with path {ImagePath} is not a valid image", imagePath);
            isValid = false;
        }

        if (isValid)
        {
            logger.LogTrace("File with path {ImagePath} is a valid image", imagePath);
        }
        else
        {
            logger.LogWarning("File with path {ImagePath} is not a valid image", imagePath);
        }

        memoryCache.Set(cacheKey, isValid, new MemoryCacheEntryOptions
        {
            SlidingExpiration = TimeSpan.FromMinutes(30),
            AbsoluteExpirationRelativeToNow = TimeSpan.FromHours(6)
        });
        return Task.FromResult(isValid);
    }

    public string? TryGetCachedClearExifPath(string logicalPath, bool isVault, string sourceAbsolute)
    {
        var targetAbsolute = ResolveClearExifTargetPath(logicalPath, isVault);
        return IsFreshCachedDerivedFile(targetAbsolute, sourceAbsolute) ? targetAbsolute : null;
    }

    public string? TryGetCachedCompressedPath(string logicalPath, int width, int height, bool isVault, string sourceAbsolute)
    {
        var targetAbsolute = ResolveCompressedTargetPath(logicalPath, width, height, isVault);
        return IsFreshCachedDerivedFile(targetAbsolute, sourceAbsolute) ? targetAbsolute : null;
    }

    private string ResolveClearExifTargetPath(string logicalPath, bool isVault)
    {
        var root = folders.GetClearExifFolder();
        var folderName = isVault ? "Vault" : "Workspace";
        var targetAbsolute = Path.Combine(root, folderName, logicalPath);
        return EnsureWithinRoot(root, targetAbsolute);
    }

    private string ResolveCompressedTargetPath(string logicalPath, int width, int height, bool isVault)
    {
        var compressedRoot = folders.GetCompressedFolder();
        var folderName = isVault ? "Vault" : "Workspace";
        var dimensionSuffix = BuildDimensionSuffix(width, height);

        // "avatar/2026/01/14/logo.png" -> "avatar/2026/01/14/" + "logo_w100.png"
        var extension = Path.GetExtension(logicalPath);
        var fileNameWithoutExt = Path.GetFileNameWithoutExtension(logicalPath);
        var directoryInStore = Path.GetDirectoryName(logicalPath) ?? string.Empty;

        var newFileName = $"{fileNameWithoutExt}{dimensionSuffix}{extension}";
        var targetAbsolute = Path.Combine(compressedRoot, folderName, directoryInStore, newFileName);
        return EnsureWithinRoot(compressedRoot, targetAbsolute);
    }

    private static string EnsureWithinRoot(string rootPath, string candidatePath)
    {
        var fullRoot = Path.GetFullPath(rootPath);
        if (!fullRoot.EndsWith(Path.DirectorySeparatorChar))
        {
            fullRoot += Path.DirectorySeparatorChar;
        }

        var fullCandidate = Path.GetFullPath(candidatePath);
        if (!fullCandidate.StartsWith(fullRoot, StringComparison.Ordinal))
        {
            throw new ArgumentException("Attempted to access a path outside the image cache root.");
        }

        return fullCandidate;
    }

    private static bool IsFreshCachedDerivedFile(string targetAbsolute, string sourceAbsolute)
    {
        var targetInfo = new FileInfo(targetAbsolute);
        if (!targetInfo.Exists || targetInfo.Length <= 0)
        {
            return false;
        }

        var sourceInfo = new FileInfo(sourceAbsolute);
        if (!sourceInfo.Exists)
        {
            return false;
        }

        return targetInfo.LastWriteTimeUtc >= sourceInfo.LastWriteTimeUtc;
    }

    /// <summary>
    /// Clears the EXIF data while retaining the same resolution,
    /// then writes the result to the "ClearExif" subdirectory.
    /// </summary>
    public async Task<string> ClearExifAsync(string logicalPath, bool isVault = false)
    {
        // 1. Resolve source path (Workspace)
        var sourceAbsolute = storageService.GetFilePhysicalPath(logicalPath, isVault);

        // 2. Resolve target path (ClearExif/logicalPath)
        var targetAbsolute = ResolveClearExifTargetPath(logicalPath, isVault);

        // 3. Check cache
        if (IsFreshCachedDerivedFile(targetAbsolute, sourceAbsolute))
        {
            logger.LogInformation("EXIF-cleared file already exists: {Target}", targetAbsolute);
            return targetAbsolute;
        }

        // 4. Ensure target directory exists
        var targetDir = Path.GetDirectoryName(targetAbsolute);
        if (!Directory.Exists(targetDir)) Directory.CreateDirectory(targetDir!);

        // 5. Process
        var lockOnCreatedFile = fileLockProvider.GetLock(targetAbsolute);
        await lockOnCreatedFile.WaitAsync();
        try
        {
            // Double check inside lock
            if (IsFreshCachedDerivedFile(targetAbsolute, sourceAbsolute))
            {
                return targetAbsolute;
            }

            await GlobalProcessingGate.WaitAsync();
            try
            {
                await WaitTillFileCanBeReadAsync(sourceAbsolute);

                using var codec = SKCodec.Create(sourceAbsolute);
                if (codec == null)
                {
                    logger.LogWarning("Not a known image format; skipping EXIF clear for {Source}", sourceAbsolute);
                    return sourceAbsolute;
                }

                if (codec.Info.Width <= 0 ||
                    codec.Info.Height <= 0 ||
                    (long)codec.Info.Width * codec.Info.Height > MaxDecodedImagePixels)
                {
                    logger.LogWarning("Image exceeds maximum decoded pixel budget ({Width}x{Height}); skipping EXIF clear for {Source}",
                        codec.Info.Width, codec.Info.Height, sourceAbsolute);
                    return sourceAbsolute;
                }

                var origin = codec.EncodedOrigin;
                using var bitmap = SKBitmap.Decode(sourceAbsolute);
                if (bitmap == null)
                {
                    logger.LogWarning("Failed to decode image; returning original path for {Source}", sourceAbsolute);
                    return sourceAbsolute;
                }

                var oriented = AutoOrient(bitmap, origin);
                try
                {
                    logger.LogInformation("Clearing EXIF: {Source} -> {Target}", sourceAbsolute, targetAbsolute);
                    SaveBitmap(oriented, targetAbsolute);
                }
                finally
                {
                    if (!ReferenceEquals(oriented, bitmap))
                    {
                        oriented.Dispose();
                    }
                }
            }
            finally
            {
                GlobalProcessingGate.Release();
            }
        }
        catch (Exception e)
        {
            logger.LogError(e, "Failed to clear EXIF for {Source}", sourceAbsolute);
            return sourceAbsolute;
        }
        finally
        {
            lockOnCreatedFile.Release();
        }

        return targetAbsolute;
    }

    /// <summary>
    /// Compresses the image to the specified width/height.
    /// Also clears EXIF data.
    /// </summary>
    public async Task<string> CompressAsync(string logicalPath, int width, int height, bool isVault = false)
    {
        var sourceAbsolute = storageService.GetFilePhysicalPath(logicalPath, isVault);

        // Calculate target path in Compressed folder
        var targetAbsolute = ResolveCompressedTargetPath(logicalPath, width, height, isVault);

        if (IsFreshCachedDerivedFile(targetAbsolute, sourceAbsolute))
        {
            logger.LogInformation("Compressed file already exists: {Target}", targetAbsolute);
            return targetAbsolute;
        }

        var targetDir = Path.GetDirectoryName(targetAbsolute);
        if (!Directory.Exists(targetDir)) Directory.CreateDirectory(targetDir!);

        var lockOnCreatedFile = fileLockProvider.GetLock(targetAbsolute);
        await lockOnCreatedFile.WaitAsync();
        try
        {
            if (IsFreshCachedDerivedFile(targetAbsolute, sourceAbsolute)) return targetAbsolute;

            await GlobalProcessingGate.WaitAsync();
            try
            {
                await WaitTillFileCanBeReadAsync(sourceAbsolute);

                using var codec = SKCodec.Create(sourceAbsolute);
                if (codec == null)
                {
                    logger.LogWarning("Not a known image format; skipping compression for {Source}", sourceAbsolute);
                    return sourceAbsolute;
                }

                if (codec.Info.Width <= 0 ||
                    codec.Info.Height <= 0 ||
                    (long)codec.Info.Width * codec.Info.Height > MaxDecodedImagePixels)
                {
                    logger.LogWarning("Image exceeds maximum decoded pixel budget ({Width}x{Height}); skipping compression for {Source}",
                        codec.Info.Width, codec.Info.Height, sourceAbsolute);
                    return sourceAbsolute;
                }

                var origin = codec.EncodedOrigin;
                using var bitmap = DecodeForResize(codec, sourceAbsolute, width, height);
                if (bitmap == null)
                {
                    logger.LogWarning("Failed to decode image; returning original path for {Source}", sourceAbsolute);
                    return sourceAbsolute;
                }

                var oriented = AutoOrient(bitmap, origin);
                try
                {
                    var resized = ResizeBitmap(oriented, width, height);
                    try
                    {
                        logger.LogInformation("Compressing image {Source} -> {Target} (width={Width}, height={Height})",
                            sourceAbsolute, targetAbsolute, width, height);
                        SaveBitmap(resized, targetAbsolute);
                    }
                    finally
                    {
                        if (!ReferenceEquals(resized, oriented))
                        {
                            resized.Dispose();
                        }
                    }
                }
                finally
                {
                    if (!ReferenceEquals(oriented, bitmap))
                    {
                        oriented.Dispose();
                    }
                }
            }
            finally
            {
                GlobalProcessingGate.Release();
            }
        }
        catch (Exception e)
        {
            logger.LogError(e, "Failed to compress {Source}", sourceAbsolute);
            return sourceAbsolute;
        }
        finally
        {
            lockOnCreatedFile.Release();
        }

        return targetAbsolute;
    }

    private static SKBitmap? DecodeForResize(SKCodec codec, string sourceAbsolute, int targetWidth, int targetHeight)
    {
        if ((targetWidth > 0 || targetHeight > 0) &&
            codec.EncodedFormat is SKEncodedImageFormat.Jpeg or SKEncodedImageFormat.Webp)
        {
            var swapsDimensions = codec.EncodedOrigin is
                SKEncodedOrigin.LeftTop or
                SKEncodedOrigin.RightTop or
                SKEncodedOrigin.RightBottom or
                SKEncodedOrigin.LeftBottom;
            var orientedW = (float)(swapsDimensions ? codec.Info.Height : codec.Info.Width);
            var orientedH = (float)(swapsDimensions ? codec.Info.Width : codec.Info.Height);
            var reqW = targetWidth > 0 ? targetWidth : orientedW;
            var reqH = targetHeight > 0 ? targetHeight : orientedH;
            var desiredScale = Math.Min(1f, Math.Max(reqW / orientedW, reqH / orientedH) * 1.5f);

            if (desiredScale < 0.75f)
            {
                var scaledSize = codec.GetScaledDimensions(desiredScale);
                if (scaledSize.Width > 0 && scaledSize.Height > 0)
                {
                    var info = new SKImageInfo(
                        scaledSize.Width,
                        scaledSize.Height,
                        codec.Info.ColorType == SKColorType.Unknown ? SKColorType.Rgba8888 : codec.Info.ColorType,
                        codec.Info.AlphaType);
                    var scaledBitmap = new SKBitmap(info);
                    var decodeResult = codec.GetPixels(info, scaledBitmap.GetPixels());
                    if (decodeResult is SKCodecResult.Success or SKCodecResult.IncompleteInput)
                    {
                        return scaledBitmap;
                    }

                    scaledBitmap.Dispose();
                }
            }
        }

        return SKBitmap.Decode(sourceAbsolute);
    }

    private static string BuildDimensionSuffix(int width, int height)
    {
        if (width > 0 && height > 0) return $"_w{width}_h{height}";
        if (width > 0) return $"_w{width}";
        if (height > 0) return $"_h{height}";
        return string.Empty;
    }

    private static SKBitmap AutoOrient(SKBitmap source, SKEncodedOrigin origin)
    {
        if (origin == SKEncodedOrigin.TopLeft)
            return source;

        float[] matrixValues;
        int outW, outH;

        switch (origin)
        {
            case SKEncodedOrigin.TopRight: // Flip horizontally
                outW = source.Width;
                outH = source.Height;
                matrixValues = [-1, 0, source.Width - 1, 0, 1, 0, 0, 0, 1];
                break;
            case SKEncodedOrigin.BottomRight: // Rotate 180
                outW = source.Width;
                outH = source.Height;
                matrixValues = [-1, 0, source.Width - 1, 0, -1, source.Height - 1, 0, 0, 1];
                break;
            case SKEncodedOrigin.BottomLeft: // Flip vertically
                outW = source.Width;
                outH = source.Height;
                matrixValues = [1, 0, 0, 0, -1, source.Height - 1, 0, 0, 1];
                break;
            case SKEncodedOrigin.LeftTop: // Transpose
                outW = source.Height;
                outH = source.Width;
                matrixValues = [0, 1, 0, 1, 0, 0, 0, 0, 1];
                break;
            case SKEncodedOrigin.RightTop: // Rotate 90 CW
                outW = source.Height;
                outH = source.Width;
                matrixValues = [0, -1, source.Height - 1, 1, 0, 0, 0, 0, 1];
                break;
            case SKEncodedOrigin.RightBottom: // Transverse
                outW = source.Height;
                outH = source.Width;
                matrixValues = [0, -1, source.Height - 1, -1, 0, source.Width - 1, 0, 0, 1];
                break;
            case SKEncodedOrigin.LeftBottom: // Rotate 270 CW
                outW = source.Height;
                outH = source.Width;
                matrixValues = [0, 1, 0, -1, 0, source.Width - 1, 0, 0, 1];
                break;
            default:
                return source;
        }

        var result = new SKBitmap(outW, outH);
        using var canvas = new SKCanvas(result);
        var matrix = new SKMatrix { Values = matrixValues };
        canvas.SetMatrix(matrix);
        using var sourceImage = SKImage.FromBitmap(source);
        canvas.DrawImage(sourceImage, 0, 0, SKSamplingOptions.Default);
        canvas.Flush();
        return result;
    }

    public const int MaxOutputDimension = SizeCalculator.MaxSize; // 2048
    public const long MaxOutputPixels = 4_194_304; // 2048 * 2048
    public const int MaxUpscaleDimension = 256; // Allow small avatar/icon normalization up to 256px while blocking OOM upscale attacks

    private static SKBitmap ResizeBitmap(SKBitmap source, int targetWidth, int targetHeight)
    {
        if (targetWidth <= 0 && targetHeight <= 0)
            return source;

        var maxAllowedW = Math.Min(MaxOutputDimension, Math.Max(source.Width, MaxUpscaleDimension));
        var maxAllowedH = Math.Min(MaxOutputDimension, Math.Max(source.Height, MaxUpscaleDimension));
        var cappedW = targetWidth > 0 ? Math.Min(targetWidth, maxAllowedW) : 0;
        var cappedH = targetHeight > 0 ? Math.Min(targetHeight, maxAllowedH) : 0;

        int finalWidth, finalHeight;

        if (cappedW <= 0)
        {
            var ratio = (double)cappedH / source.Height;
            finalWidth = Math.Max(1, (int)Math.Round(source.Width * ratio));
            finalHeight = cappedH;
        }
        else if (cappedH <= 0)
        {
            var ratio = (double)cappedW / source.Width;
            finalWidth = cappedW;
            finalHeight = Math.Max(1, (int)Math.Round(source.Height * ratio));
        }
        else
        {
            finalWidth = cappedW;
            finalHeight = cappedH;
        }

        // Guard against extreme aspect ratios causing excessive output height/width or pixel count.
        if (finalWidth > MaxOutputDimension || finalHeight > MaxOutputDimension)
        {
            var scale = Math.Min((double)MaxOutputDimension / finalWidth, (double)MaxOutputDimension / finalHeight);
            finalWidth = Math.Max(1, (int)Math.Floor(finalWidth * scale));
            finalHeight = Math.Max(1, (int)Math.Floor(finalHeight * scale));
        }

        if ((long)finalWidth * finalHeight > MaxOutputPixels)
        {
            var scale = Math.Sqrt(MaxOutputPixels / ((double)finalWidth * finalHeight));
            finalWidth = Math.Max(1, (int)Math.Floor(finalWidth * scale));
            finalHeight = Math.Max(1, (int)Math.Floor(finalHeight * scale));
        }

        if (finalWidth == source.Width && finalHeight == source.Height)
        {
            return source;
        }

        var result = new SKBitmap(finalWidth, finalHeight);
        using var canvas = new SKCanvas(result);
        var paint = new SKPaint();
        paint.IsAntialias = true;
        using (paint)
        {
            using var sourceImage = SKImage.FromBitmap(source);
            canvas.DrawImage(
                sourceImage,
                new SKRect(0, 0, source.Width, source.Height),
                new SKRect(0, 0, finalWidth, finalHeight),
                SKSamplingOptions.Default,
                paint);
        }
        canvas.Flush();
        return result;
    }

    private static void SaveBitmap(SKBitmap bitmap, string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        var format = ext switch
        {
            ".jpg" or ".jpeg" => SKEncodedImageFormat.Jpeg,
            ".png" => SKEncodedImageFormat.Png,
            ".gif" => SKEncodedImageFormat.Gif,
            ".webp" => SKEncodedImageFormat.Webp,
            ".bmp" => SKEncodedImageFormat.Bmp,
            _ => SKEncodedImageFormat.Png
        };

        using var image = SKImage.FromBitmap(bitmap);
        // Some formats (GIF, BMP) may not be supported for encoding in all SkiaSharp builds.
        // Fall back to PNG if the requested format encoding fails.
        using var data = image.Encode(format, format == SKEncodedImageFormat.Jpeg ? 90 : 100)
            ?? image.Encode(SKEncodedImageFormat.Png, 100);
        var tempPath = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                data.SaveTo(stream);
                stream.Flush();
            }

            File.Move(tempPath, path, overwrite: true);
        }
        catch
        {
            try
            {
                if (File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }
            }
            catch
            {
                // Ignore cleanup errors on failed temp writes.
            }

            throw;
        }
    }

    private async Task WaitTillFileCanBeReadAsync(string path)
    {
        // Don't wait forever
        int retries = 0;
        while (!FileCanBeRead(path) && retries < 20)
        {
            await Task.Delay(100);
            retries++;
        }
    }

    private bool FileCanBeRead(string path)
    {
        try
        {
            using var stream = File.Open(path, FileMode.Open, FileAccess.Read);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
