namespace MauiApp.Services;

public interface IPdfOcrService
{
    /// <summary>
    /// Extracts text from the input PDF using OCR and saves the result to a text file in the output directory.
    /// </summary>
    /// <param name="input">Path to the input PDF.</param>
    /// <param name="outputDirectory">Target directory for the text file.</param>
    /// <returns>Path to the created text file.</returns>
    Task<string> ExtractTextAsync(string input, string outputDirectory);

    /// <summary>
    /// Performs OCR on each page of the input PDF and saves the extracted text to a .txt file.
    /// </summary>
    /// <param name="inputPdfPath">Path to the source PDF file.</param>
    /// <param name="outputTxtPath">Optional destination path for the output text file.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Path to the generated text file.</returns>
    Task<string> OcrAsync(string inputPdfPath, string? outputTxtPath = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Alias for OcrAsync to conform to common tool execution conventions.
    /// </summary>
    Task<string> ProcessAsync(string inputPdfPath, string? outputTxtPath = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Extracts text from each page without persisting to disk.
    /// </summary>
    Task<string> RecognizeTextFromPdfAsync(string inputPdfPath, CancellationToken cancellationToken = default);

    /// <summary>
    /// Recognizes text from raw image bytes.
    /// </summary>
    Task<string> RecognizeTextFromImageAsync(byte[] imageBytes, CancellationToken cancellationToken = default);
}