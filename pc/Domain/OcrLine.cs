using Ps5SubTranslator.Settings;

namespace Ps5SubTranslator.Domain;

/// <summary>One line of text found by OCR, with its position as fractions of the captured image.</summary>
/// <param name="Text">Recognised text.</param>
/// <param name="Bounds">Position relative to the captured image.</param>
public sealed record OcrLine(string Text, NormalizedRect Bounds);
