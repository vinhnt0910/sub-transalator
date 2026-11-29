namespace Ps5SubTranslator.Ocr;

/// <summary>One speaker's part of a subtitle read ("Freya: Time to unite the realms."). Speaker is empty when unlabelled.</summary>
/// <param name="Speaker">Speaker name as shown (all-caps names become title case), or empty.</param>
/// <param name="Body">What that speaker says.</param>
public sealed record SpeakerSegment(string Speaker, string Body)
{
  /// <summary>The segment as subtitle text, with a normalised "Name: " label.</summary>
  public override string ToString() => Speaker.Length > 0 ? $"{Speaker}: {Body}" : Body;
}
