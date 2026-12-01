using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using Ps5SubTranslator.Domain;
using Ps5SubTranslator.Settings;

namespace Ps5SubTranslator.Ocr;

/// <summary>
/// Reads subtitle rows with a PaddleOCR recognition model (PP-OCRv6) through ONNX Runtime, on the GPU (DirectML) or the
/// CPU. Windows OCR only finds where the rows are; this model reads them from the original picture, which removes
/// most misreads ("Minnir.•", "tinne", "/7fa"). When the model is missing or fails to load, Windows OCR text is used.
/// </summary>
public sealed class OnnxTextRecognizer : IDisposable
{
  private const int InputHeight = 48;
  private const double VerticalPadShare = 0.25;   // of the row height, so tall letters are not cut
  private const int MinCropPixels = 4;
  private const string SentenceEnders = ".!?…\"'”’)-–—";
  private const int CpuWidthStep = 32;           // on the CPU a row is read at its width rounded up to this
  private const string ModelFile = "inference.onnx";
  private const string DictionaryFile = "inference.yml";
  private const double RegionCenter = 0.5;          // subtitles are centred in the drawn region
  private const double WideRowMargin = 0.03;        // share of the region width added on each side of the block
  private const double ShortRowHeights = 2.0;       // a row this many row heights short of the block is read wide too
  private const int MaxMissShareDivisor = 4;        // up to a quarter of the inner words may be misread differently
  private const int MinExtraLetters = 3;
  private const int CpuThreads = 4;                // leaves cores for video decoding and Windows OCR
  private const float PixelScale = 127.5f;          // (p / 255 - 0.5) / 0.5 == p / 127.5 - 1
  private static readonly int[] _widthBuckets = [320, 640, 960, 1280, 1600, 1920, 2560, 3200];   // few shapes: the GPU compiles each once

  private readonly InferenceSession? _session;
  private readonly string[] _characters = [];
  private readonly string _inputName = string.Empty;
  private readonly bool _isWideRows;
  private readonly double _sidePad;
  private bool _isCpuFallback;
  private readonly bool _isCpu;
  private SessionOptions? _options;

  /// <summary>Constructor: loads the model named by <see cref="TranslatorSettings.RecognizerModel"/>, if any.</summary>
  public OnnxTextRecognizer(IOptions<TranslatorSettings> options, ILogger<OnnxTextRecognizer> logger)
  {
    var settings = options.Value;
    _isWideRows = settings.RecognizerWideRows;
    _sidePad = settings.RecognizerSidePad;
    if (string.IsNullOrWhiteSpace(settings.RecognizerModel))
    {
      return;
    }

    var folder = Path.IsPathRooted(settings.RecognizerModel)
      ? settings.RecognizerModel
      : Path.Combine(AppContext.BaseDirectory, settings.RecognizerModel);
    var modelPath = Path.Combine(folder, ModelFile);
    var dictionaryPath = Path.Combine(folder, DictionaryFile);
    if (!File.Exists(modelPath) || !File.Exists(dictionaryPath))
    {
      logger.LogWarning("Recognizer model not found in {Folder}; using Windows OCR text", folder);
      return;
    }

    _characters = LoadDictionary(dictionaryPath);
    _session = CreateSession(modelPath, settings.RecognizerDevice, logger);
    _inputName = _session?.InputMetadata.Keys.First() ?? string.Empty;
    Device = _session is null ? string.Empty : settings.RecognizerDevice >= 0 && !_isCpuFallback ? $"GPU {settings.RecognizerDevice}" : "CPU";
    _isCpu = settings.RecognizerDevice < 0 || _isCpuFallback;
  }

  /// <summary>True when the model loaded and <see cref="ReadRows"/> uses it.</summary>
  public bool IsAvailable => _session is not null;

  /// <summary>Where the model runs ("GPU 1" or "CPU"), or empty when it is not used.</summary>
  public string Device { get; } = string.Empty;

  /// <summary>
  /// Reads every row found by Windows OCR again with the model, from <paramref name="frame"/> (the unfiltered picture).
  /// Returns one line per row, in reading order.
  /// </summary>
  public IReadOnlyList<OcrLine> ReadRows(Bitmap frame, IReadOnlyList<OcrLine> windowsLines)
  {
    var result = new List<OcrLine>();
    var rows = OcrRows.Group(windowsLines);
    (double Left, double Right)? block = _isWideRows && rows.Count > 0 ? SubtitleBlock(rows) : null;
    for (var index = 0; index < rows.Count; index++)
    {
      var bounds = OcrRows.Bounds(rows[index]);
      var text = Read(frame, bounds);
      if (block is { } span && IsShortOfBlock(bounds, span, frame) && LooksCut(text, index == 0, index == rows.Count - 1))
      {
        // Part of the row may sit over a bright background Windows OCR could not see: read the whole block width and
        // keep it only when it holds the narrow read plus more, so a good read is never replaced by a worse one. Only
        // a read that looks cut is read again: reading every short row wide too tripled the time (Hogwarts 35 -> 101
        // ms a frame) for no more exact lines, since most short rows are just the last row of a sentence.
        var wide = new NormalizedRect { X = span.Left, Y = bounds.Y, Width = span.Right - span.Left, Height = bounds.Height };
        var wideText = Read(frame, wide);
        var narrow = text.Length > 0 ? text : string.Join(' ', rows[index].Select(l => l.Text));   // nothing read: what Windows OCR saw
        if (Extends(wideText, narrow))
        {
          (text, bounds) = (wideText, wide);
        }
      }

      if (text.Length > 0)
      {
        result.Add(new OcrLine(text, bounds));
      }
    }

    return result;
  }

  /// <summary>
  /// True when a read looks cut off: the first row does not start a sentence (a small letter: "hat is it?") or the last
  /// row does not end one ("Freya: Not quite, we"). Inner rows of a block start and end mid-sentence by design.
  /// </summary>
  private static bool LooksCut(string text, bool isFirstRow, bool isLastRow)
  {
    var trimmed = text.Trim().TrimStart('"', '\'', '“', '‘', '.', '…', '(', '-', '–', '—', ' ');
    if (trimmed.Length == 0)
    {
      return true;
    }

    var cutStart = isFirstRow && !char.IsUpper(trimmed[0]) && !char.IsDigit(trimmed[0]);
    var cutEnd = isLastRow && !SentenceEnders.Contains(trimmed[^1]);
    return cutStart || cutEnd;
  }

  /// <summary>True when the row leaves more than a few letters' width of the subtitle block empty on either side.</summary>
  private static bool IsShortOfBlock(NormalizedRect row, (double Left, double Right) block, Bitmap frame)
  {
    var allowed = row.Height * frame.Height * ShortRowHeights / frame.Width;   // in shares of the region width
    var inner = (Left: block.Left + WideRowMargin, Right: block.Right - WideRowMargin);
    return row.X - inner.Left > allowed || inner.Right - (row.X + row.Width) > allowed;
  }

  /// <summary>
  /// The wide read holds the narrow text's words in order and has more letters. Words cut at the narrow crop's edges
  /// ("lot" for "Not") and about one word in four (OCR misreads like "l'm") may differ.
  /// </summary>
  private static bool Extends(string wide, string narrow)
  {
    var wideWords = SubtitleText.CacheKey(wide).Split(' ', StringSplitOptions.RemoveEmptyEntries);
    var narrowWords = SubtitleText.CacheKey(narrow).Split(' ', StringSplitOptions.RemoveEmptyEntries);
    var position = 0;
    var missed = 0;
    for (var i = 0; i < narrowWords.Length; i++)
    {
      var found = Array.IndexOf(wideWords, narrowWords[i], position);
      if (found >= 0)
      {
        position = found + 1;
      }
      else if (i > 0 && i < narrowWords.Length - 1)
      {
        missed++;
      }
    }

    var letters = (string s) => s.Count(char.IsLetter);
    return wideWords.Length > 0 && missed <= (narrowWords.Length + MaxMissShareDivisor - 1) / MaxMissShareDivisor
      && letters(wide) >= letters(narrow) + MinExtraLetters;
  }

  /// <summary>
  /// The horizontal span every row is read across. Windows OCR finds rows on the white-filtered picture, so over a
  /// bright background (snow) it sees only the part of a row in front of something dark ("Freya: Not quite." of a
  /// whole line). Subtitles are centred in the region the player drew, so the span is the widest row extent mirrored
  /// around the region's centre, plus a margin; the model then reads the whole row from the unfiltered picture, where
  /// the letters' dark outline still shows them.
  /// </summary>
  private static (double Left, double Right) SubtitleBlock(IReadOnlyList<IReadOnlyList<OcrLine>> rows)
  {
    var left = rows.Min(r => OcrRows.Bounds(r).X);
    var right = rows.Max(r => OcrRows.Bounds(r).X + OcrRows.Bounds(r).Width);
    var half = Math.Max(RegionCenter - left, right - RegionCenter) + WideRowMargin;
    return (Math.Max(0, RegionCenter - half), Math.Min(1, RegionCenter + half));
  }

  /// <summary>Releases the model.</summary>
  public void Dispose()
  {
    _session?.Dispose();
    _options?.Dispose();
  }

  private string Read(Bitmap frame, NormalizedRect region)
  {
    var rowHeight = region.Height * frame.Height;
    var x0 = (int)Math.Max(0, (region.X * frame.Width) - (rowHeight * _sidePad));
    var y0 = (int)Math.Max(0, (region.Y * frame.Height) - (rowHeight * VerticalPadShare));
    var x1 = (int)Math.Min(frame.Width, ((region.X + region.Width) * frame.Width) + (rowHeight * _sidePad));
    var y1 = (int)Math.Min(frame.Height, ((region.Y + region.Height) * frame.Height) + (rowHeight * VerticalPadShare));
    if (_session is null || x1 - x0 < MinCropPixels || y1 - y0 < MinCropPixels)
    {
      return string.Empty;
    }

    var width = Math.Max(MinCropPixels, (int)Math.Round((double)(x1 - x0) * InputHeight / (y1 - y0)));
    // The GPU compiles each input shape once, so it gets a few fixed widths; the CPU has no such cost and reads the
    // row at its own width (rounded up a little), not padded to the next bucket.
    var bucket = _isCpu
      ? Math.Min(_widthBuckets[^1], (width + CpuWidthStep - 1) / CpuWidthStep * CpuWidthStep)
      : _widthBuckets.FirstOrDefault(b => b >= width, _widthBuckets[^1]);
    width = Math.Min(width, bucket);
    var tensor = ToTensor(frame, new Rectangle(x0, y0, x1 - x0, y1 - y0), width, bucket);
    using var results = _session.Run([NamedOnnxValue.CreateFromTensor(_inputName, tensor)]);
    return Decode(results.First().AsTensor<float>());
  }

  /// <summary>Crops and resizes to the model height, as BGR scaled to [-1, 1]; the rest of the bucket width stays 0.</summary>
  private static DenseTensor<float> ToTensor(Bitmap frame, Rectangle crop, int width, int bucket)
  {
    using var resized = new Bitmap(width, InputHeight, PixelFormat.Format24bppRgb);
    using (var graphics = Graphics.FromImage(resized))
    {
      graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
      graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
      graphics.DrawImage(frame, new Rectangle(0, 0, width, InputHeight), crop, GraphicsUnit.Pixel);
    }

    var data = resized.LockBits(new Rectangle(0, 0, width, InputHeight), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
    var bytes = new byte[data.Stride * InputHeight];
    Marshal.Copy(data.Scan0, bytes, 0, bytes.Length);
    resized.UnlockBits(data);

    var tensor = new DenseTensor<float>([1, 3, InputHeight, bucket]);
    var span = tensor.Buffer.Span;
    var plane = InputHeight * bucket;
    for (var y = 0; y < InputHeight; y++)
    {
      for (var x = 0; x < width; x++)
      {
        var source = (y * data.Stride) + (x * 3);   // memory order B, G, R: what the model was trained on
        var target = (y * bucket) + x;
        span[target] = (bytes[source] / PixelScale) - 1f;
        span[plane + target] = (bytes[source + 1] / PixelScale) - 1f;
        span[(2 * plane) + target] = (bytes[source + 2] / PixelScale) - 1f;
      }
    }

    return tensor;
  }

  /// <summary>Greedy CTC decoding: best class per step, repeats merged, class 0 (blank) dropped.</summary>
  private string Decode(Tensor<float> output)
  {
    var steps = output.Dimensions[1];
    var classes = output.Dimensions[2];
    // Raw buffer, not the indexer: about 19,000 classes per step makes the indexer the slowest part of a read.
    ReadOnlySpan<float> scores = output is DenseTensor<float> dense ? dense.Buffer.Span : output.ToArray();
    var text = new StringBuilder();
    var previous = -1;
    for (var t = 0; t < steps; t++)
    {
      var step = scores.Slice(t * classes, classes);
      var best = 0;
      var bestScore = float.MinValue;
      for (var c = 0; c < step.Length; c++)
      {
        if (step[c] > bestScore)
        {
          bestScore = step[c];
          best = c;
        }
      }

      if (best != 0 && best != previous && best - 1 < _characters.Length)
      {
        text.Append(_characters[best - 1]);
      }

      previous = best;
    }

    return text.ToString().Trim();
  }

  private InferenceSession? CreateSession(string modelPath, int device, ILogger logger)
  {
    if (device >= 0)
    {
      try
      {
        // Kept alive with the session: DirectML runs much slower when its options are released early.
        var gpu = new SessionOptions { GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL, EnableMemoryPattern = false, ExecutionMode = ExecutionMode.ORT_SEQUENTIAL };
        _options = gpu;
        gpu.AppendExecutionProvider_DML(device);
        var session = new InferenceSession(modelPath, gpu);
        logger.LogInformation("Recognizer {Model} runs on DirectML device {Device}", modelPath, device);
        return session;
      }
      catch (OnnxRuntimeException ex)
      {
        logger.LogWarning(ex, "DirectML device {Device} failed; running the recognizer on the CPU", device);
        _isCpuFallback = true;
      }
    }

    try
    {
      _options?.Dispose();
      var cpu = new SessionOptions { GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL, IntraOpNumThreads = CpuThreads };
      _options = cpu;
      return new InferenceSession(modelPath, cpu);
    }
    catch (OnnxRuntimeException ex)
    {
      logger.LogError(ex, "Recognizer {Model} could not be loaded; using Windows OCR text", modelPath);
      return null;
    }
  }

  /// <summary>Reads the "character_dict:" list of the model's inference.yml; a space is the last class (use_space_char).</summary>
  private static string[] LoadDictionary(string path)
  {
    const string ItemPrefix = "  - ";
    var lines = File.ReadAllLines(path);
    var start = Array.FindIndex(lines, l => l.Trim() == "character_dict:");
    var characters = new List<string>();
    for (var i = start + 1; start >= 0 && i < lines.Length && lines[i].StartsWith(ItemPrefix, StringComparison.Ordinal); i++)
    {
      var item = lines[i][ItemPrefix.Length..];
      if (item.Length >= 2 && item[0] == '\'' && item[^1] == '\'')
      {
        item = item[1..^1].Replace("''", "'");
      }
      else if (item.Length >= 2 && item[0] == '"' && item[^1] == '"')
      {
        item = Regex.Unescape(item[1..^1]);
      }

      characters.Add(item);
    }

    characters.Add(" ");
    return [.. characters];
  }
}
