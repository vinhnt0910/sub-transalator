using System.Text.RegularExpressions;

namespace Ps5SubTranslator.Ocr;

/// <summary>
/// Controller buttons (PlayStation and Xbox) and the prompt words games print next to them ("R3 MEDITATE", "△ OPEN",
/// "RB INTERACT"). OCR reads a button icon as its name ("R3"), often glued to the action ("R3MEDITATE") and to the end
/// of a subtitle ("Moving out. R3MEDITATE"). Such prompts are removed before a line is translated, and a read that is
/// only a prompt ("EXAMINE", "LEVEL 1") is dropped.
/// </summary>
public static partial class ControllerButtons
{
  /// <summary>PlayStation (DualSense) buttons as OCR reads them: shapes, letters for the shapes, and named buttons.</summary>
  public static readonly IReadOnlyList<string> PlayStation =
  [
    "✕", "×", "X", "○", "◯", "O", "□", "△",
    "L1", "L2", "L3", "R1", "R2", "R3",
    "OPTIONS", "CREATE", "SHARE", "PS", "TOUCHPAD", "TOUCH PAD",
  ];

  /// <summary>Xbox controller buttons as OCR reads them.</summary>
  public static readonly IReadOnlyList<string> Xbox =
  [
    "A", "B", "X", "Y",
    "LB", "RB", "LT", "RT", "LS", "RS",
    "VIEW", "MENU",
  ];

  /// <summary>
  /// Actions games print next to a button. A read that is only one of these (with or without its button) is a prompt:
  /// dialogue would end its sentence ("Open!") or have more words.
  /// </summary>
  public static readonly IReadOnlyList<string> PromptWords =
  [
    "MEDITATE", "EXAMINE", "INSPECT", "INTERACT", "OPEN", "CLOSE", "TALK", "USE", "LOOT", "PICK UP", "TAKE",
    "COLLECT", "GRAB", "CLIMB", "JUMP", "PUSH", "PULL", "SLICE", "SCAN", "SEARCH", "READ", "REST", "SAVE",
    "SKIP", "HOLD", "PRESS", "CONTINUE", "CONFIRM", "CANCEL", "BACK", "SELECT", "ENTER", "EXIT", "EQUIP",
    "LEVEL UP", "SKILL TREE", "MAP", "INVENTORY",
  ];

  private const int MaxPromptCapitalWords = 3;

  // Buttons with two or more characters: a word of their own that a subtitle never holds ("R3", "LB", "OPTIONS").
  // One-letter buttons (A, B, X, Y, O) are English words or initials, so they count only when the whole read is a
  // prompt (see IsPromptOnly) or before a colon (InterfaceText).
  private static readonly string NamedButtons = string.Join('|',
    PlayStation.Concat(Xbox).Where(b => b.Length >= 2 && b.All(char.IsLetterOrDigit)).Distinct().OrderByDescending(b => b.Length).Select(Regex.Escape));

  private static readonly string Shapes = string.Concat(PlayStation.Where(b => b.Length == 1 && !char.IsLetter(b[0])));

  private static readonly Regex PromptPattern = new(
    $@"(?<![\p{{L}}\p{{N}}])(?:{NamedButtons}|[{Shapes}])[\s·•:\-]*(?:\p{{Lu}}{{3,}}(?:\s+\p{{Lu}}{{2,}}){{0,{MaxPromptCapitalWords - 1}}}|(?i:{PromptAlternatives()})\b)(?![\p{{Ll}}])",
    RegexOptions.Compiled);

  private static readonly Regex PromptOnlyPattern = new(
    $@"^[\s·•:\-]*(?:(?:{NamedButtons}|[ABXYO{Shapes}])[\s·•:\-]*)?(?:{PromptAlternatives()})[\s·•:\-]*$|^LEVEL\s*\d+$",
    RegexOptions.Compiled | RegexOptions.IgnoreCase);

  /// <summary>True when the whole read is a button prompt ("EXAMINE", "R3 MEDITATE", "X OPEN", "LEVEL 1").</summary>
  public static bool IsPromptOnly(string text) => PromptOnlyPattern.IsMatch(text.Trim());

  /// <summary>
  /// <paramref name="text"/> without its button prompts ("Moving out. R3MEDITATE" -> "Moving out."); unchanged when it
  /// holds none.
  /// </summary>
  public static string RemovePrompts(string text) => PromptPattern.Replace(text, " ");

  private static string PromptAlternatives() =>
    string.Join('|', PromptWords.OrderByDescending(w => w.Length).Select(w => Regex.Escape(w).Replace("\\ ", "\\s*")));
}
