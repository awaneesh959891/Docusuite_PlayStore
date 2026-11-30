#pragma warning disable CA1416

using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Maui.Storage;
using PdfSharp.Pdf;
using PdfSharp.Pdf.Content;
using PdfSharp.Pdf.Content.Objects;
using PdfSharp.Pdf.Advanced;
using PdfSharp.Pdf.IO;

#if WINDOWS
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;
#endif

namespace MauiApp.Services;

public class PdfOcrService : IPdfOcrService
{
    public async Task<string> ExtractTextAsync(string input, string outputDirectory)
    {
        Directory.CreateDirectory(outputDirectory);
        var baseName = Path.GetFileNameWithoutExtension(input);
        var target = Path.Combine(outputDirectory, $"{baseName}_ocr.txt");
        return await OcrAsync(input, target);
    }

    public Task<string> ProcessAsync(string inputPdfPath, string? outputTxtPath = null, CancellationToken cancellationToken = default)
        => OcrAsync(inputPdfPath, outputTxtPath, cancellationToken);

    public async Task<string> OcrAsync(string inputPdfPath, string? outputTxtPath = null, CancellationToken cancellationToken = default)
    {
        if (!File.Exists(inputPdfPath))
            throw new FileNotFoundException("PDF file not found.", inputPdfPath);

        var extractedText = await RecognizeTextFromPdfAsync(inputPdfPath, cancellationToken);

        string targetPath;
        if (!string.IsNullOrWhiteSpace(outputTxtPath))
        {
            targetPath = outputTxtPath;
        }
        else
        {
            var baseDirectory = Path.GetDirectoryName(inputPdfPath) ?? FileSystem.CacheDirectory;
            var baseName = Path.GetFileNameWithoutExtension(inputPdfPath);
            targetPath = Path.Combine(baseDirectory, $"{baseName}_ocr.txt");
        }

        targetPath = EnsureUniqueFilePath(targetPath);

        var directory = Path.GetDirectoryName(targetPath);
        if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
            Directory.CreateDirectory(directory);

        await File.WriteAllTextAsync(targetPath, extractedText, Encoding.UTF8, cancellationToken);
        return targetPath;
    }

    public async Task<string> RecognizeTextFromPdfAsync(string inputPdfPath, CancellationToken cancellationToken = default)
    {
        var sb = new StringBuilder();
        var pageImages = RenderPdfPages(inputPdfPath);

        if (pageImages.Count > 0)
        {
            for (int i = 0; i < pageImages.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                sb.AppendLine($"--- Page {i + 1} ---");

                var pageText = await RecognizeTextFromImageAsync(pageImages[i], cancellationToken);
                if (string.IsNullOrWhiteSpace(pageText) || pageText.StartsWith("[Windows OCR", StringComparison.OrdinalIgnoreCase))
                {
                    var directText = ExtractDirectStreamText(inputPdfPath, i);
                    if (!string.IsNullOrWhiteSpace(directText))
                        pageText = directText;
                }
                {
                    pageText = ExtractDirectStreamText(inputPdfPath, i);
                }

                sb.AppendLine(string.IsNullOrWhiteSpace(pageText) ? "[No text detected on this page]" : pageText.Trim());
                sb.AppendLine();
            }
        }
        else
        {
            var directText = ExtractAllDirectStreamText(inputPdfPath);
            if (!string.IsNullOrWhiteSpace(directText))
                sb.Append(directText);
            else
                sb.AppendLine("[No text detected in document]");
        }

        return sb.ToString().TrimEnd();
    }

    public async Task<string> RecognizeTextFromImageAsync(byte[] imageBytes, CancellationToken cancellationToken = default)
    {
        if (imageBytes.Length == 0)
            return string.Empty;

#if WINDOWS
        try
        {
            var ocrEngine = OcrEngine.TryCreateFromUserProfileLanguages();
            if (ocrEngine == null)
            {
                foreach (var tag in new[] { "en-US", "en-GB", "en" })
                {
                    var lang = new Windows.Globalization.Language(tag);
                    if (OcrEngine.IsLanguageSupported(lang))
                    {
                        ocrEngine = OcrEngine.TryCreateFromLanguage(lang);
                        if (ocrEngine != null) break;
                    }
                }
            }
            if (ocrEngine == null && OcrEngine.AvailableRecognizerLanguages.Count > 0)
            {
                ocrEngine = OcrEngine.TryCreateFromLanguage(OcrEngine.AvailableRecognizerLanguages[0]);
            }

            if (ocrEngine != null)
            {
                using var memStream = new InMemoryRandomAccessStream();
                using (var dataWriter = new DataWriter(memStream))
                {
                    dataWriter.WriteBytes(imageBytes);
                    await dataWriter.StoreAsync().AsTask(cancellationToken);
                    dataWriter.DetachStream();
                }

                memStream.Seek(0);
                var decoder = await BitmapDecoder.CreateAsync(memStream).AsTask(cancellationToken);
                var maxDim = OcrEngine.MaxImageDimension;
                var transform = new BitmapTransform();
                if (decoder.PixelWidth > maxDim || decoder.PixelHeight > maxDim)
                {
                    var scale = (double)maxDim / Math.Max(decoder.PixelWidth, decoder.PixelHeight);
                    transform.ScaledWidth = (uint)Math.Max(1, (int)(decoder.PixelWidth * scale));
                    transform.ScaledHeight = (uint)Math.Max(1, (int)(decoder.PixelHeight * scale));
                }

                // DoNotColorManage prevents WIC from throwing when decoded Skia PNGs have no embedded ICC profile
                using var softwareBitmap = await decoder.GetSoftwareBitmapAsync(
                    BitmapPixelFormat.Bgra8,
                    BitmapAlphaMode.Premultiplied,
                    transform,
                    ExifOrientationMode.RespectExifOrientation,
                    ColorManagementMode.DoNotColorManage
                ).AsTask(cancellationToken);

                var ocrResult = await ocrEngine.RecognizeAsync(softwareBitmap).AsTask(cancellationToken);
                return ocrResult.Text?.Trim() ?? string.Empty;
            }
        }
        catch
        {
            // Ignore and fallback
        }

        if (OcrEngine.AvailableRecognizerLanguages.Count == 0)
        {
            return "[Windows OCR language pack is not installed. You can install the English OCR language pack in Windows Settings > Time & Language > Language & Region.]";
        }
#endif

        await Task.CompletedTask;
        return string.Empty;
    }

    private static List<byte[]> RenderPdfPages(string pdfPath)
    {
        var images = new List<byte[]>();
        try
        {
            var count = PdfPageRenderService.GetPageCount(pdfPath);
            for (var i = 0; i < count; i++)
            {
                try
                {
                    var bytes = PdfPageRenderService.RenderPage(pdfPath, i, 1600);
                    images.Add(bytes);
                }
                catch
                {
                    try
                    {
                        var bytes = PdfPageRenderService.RenderPage(pdfPath, i, 1100);
                        images.Add(bytes);
                    }
                    catch
                    {
                        images.Add([]);
                    }
                }
            }
        }
        catch
        {
            // Renderer fallback
        }

        return images;
    }

    private static string ExtractDirectStreamText(string pdfPath, int pageIndex)
    {
        try
        {
            using var doc = PdfReader.Open(pdfPath, PdfDocumentOpenMode.Import);
            if (pageIndex < 0 || pageIndex >= doc.PageCount)
                return string.Empty;

            var page = doc.Pages[pageIndex];
            var content = ContentReader.ReadContent(page);
            var sb = new StringBuilder();
            ExtractTextFromContent(content, sb);
            return sb.ToString().Trim();
        }
        catch
        {
            return string.Empty;
        }
    }

    private static void ExtractTextFromContent(CObject cObject, StringBuilder sb)
    {
        switch (cObject)
        {
            case COperator cOperator when cOperator.OpCode.Name is "Tj" or "TJ" or "'" or "\"":
                foreach (var operand in cOperator.Operands)
                    ExtractTextFromContent(operand, sb);
                sb.Append(' ');
                break;

            case CSequence cSequence:
                foreach (var element in cSequence)
                    ExtractTextFromContent(element, sb);
                break;

            case CString cString:
                if (!string.IsNullOrEmpty(cString.Value))
                    sb.Append(cString.Value);
                break;
        }
    }

    private static string ExtractAllDirectStreamText(string pdfPath)
    {
        try
        {
            using var doc = PdfReader.Open(pdfPath, PdfDocumentOpenMode.Import);
            var sb = new StringBuilder();
            for (int i = 0; i < doc.PageCount; i++)
            {
                var pageText = ExtractDirectStreamText(pdfPath, i);
                if (!string.IsNullOrWhiteSpace(pageText))
                {
                    sb.AppendLine($"--- Page {i + 1} ---");
                    sb.AppendLine(pageText);
                    sb.AppendLine();
                }
            }
            return sb.ToString().Trim();
        }
        catch
        {
            return string.Empty;
        }
    }

    private static string EnsureUniqueFilePath(string desiredPath)
    {
        if (!File.Exists(desiredPath))
            return desiredPath;

        var directory = Path.GetDirectoryName(desiredPath) ?? string.Empty;
        var fileName = Path.GetFileNameWithoutExtension(desiredPath);
        var ext = Path.GetExtension(desiredPath);

        int counter = 1;
        while (true)
        {
            var candidate = Path.Combine(directory, $"{fileName}_{counter}{ext}");
            if (!File.Exists(candidate))
                return candidate;

            counter++;
        }
    }
}